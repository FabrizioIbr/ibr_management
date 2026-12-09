using Ibr.Application.Ceses;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Lleva al Ledger V2 el total de truncas proporcionales que Buk reporta al corte de la
/// sincronización. Publica solo el delta contra lo ya reconocido para el vínculo/período,
/// de modo que repetir la corrida no duplique derechos.
/// </summary>
internal static class VacationBukTruncasPosting
{
    private const string Actor = "Sincronización Buk";
    // Solo ignora ruido inferior a una unidad de la escala almacenada (4 decimales).
    private const decimal Tolerance = 0.00005m;

    public static async Task<VacationBukTruncasResult> ApplyAsync(
        IbrDbContext db,
        IVacationMovementService movementService,
        int employeeId,
        IReadOnlyList<BukEarnedVacation> evidence,
        DateOnly today,
        CancellationToken cancellationToken = default)
    {
        var employee = await db.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == employeeId, cancellationToken);
        if (employee?.HireDate is not { } hireDate || hireDate > today)
            return VacationBukTruncasResult.Empty;

        // La trunca actual es evidencia C3 vigente: una revisión histórica de confianza no debe
        // congelar el devengo actual. La ambigüedad del período actual la valida el llamador
        // (HasAmbiguousCurrentTruncasAsync). Las protecciones de reducción/consolidado siguen.
        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => period.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);
        var anchor = VacationPeriodResolver.ResolveAnchor(hireDate, employeePeriods);
        if (anchor is null) return VacationBukTruncasResult.Empty;

        var current = VacationPeriodResolver.Generate(anchor.Value, today, extraFuture: 0).LastOrDefault();
        if (current is null) return VacationBukTruncasResult.Empty;

        var proportional = evidence
            .Where(item => item.Proportional == true
                           && DateOnly.TryParse(item.PeriodStartDate, out var start)
                           && start >= hireDate
                           && start <= today
                           && string.Equals(Label(start), current.Label, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (proportional.Count == 0) return VacationBukTruncasResult.Empty;

        // Si Buk ya publicó el derecho consolidado del período, la transición Truncas→Legales
        // pertenece al cierre por aniversario. Postear aquí el recorte a cero borraría las truncas
        // antes de que el cierre pueda reclasificarlas.
        var hasConsolidated = evidence.Any(item =>
            item.Proportional != true
            && item.Compensated != true
            && item.EarnedDays > 0m
            && item.VacationDefinitionId != VacationDefinition.DefinicionLegalesVencidasId
            && DateOnly.TryParse(item.PeriodStartDate, out var consolidatedStart)
            && string.Equals(Label(consolidatedStart), current.Label, StringComparison.OrdinalIgnoreCase));

        var expected = Round(proportional.Sum(item => item.EarnedDays));
        var vinculo = CesesClaves.VinculoLaboralId(employeeId, hireDate);
        var truncas = await ComputeDeltaAsync(
            db, employeeId, vinculo, current.Label, expected, includeNullVinculo: false, cancellationToken);
        var recognized = truncas.Recognized;

        // Si Buk ya publicó el derecho consolidado del período, la transición Truncas→Legales
        // pertenece al cierre por aniversario. Postear aquí el recorte a cero borraría las truncas
        // antes de que el cierre pueda reclasificarlas.
        if (hasConsolidated)
        {
            return new VacationBukTruncasResult(false, expected, recognized, 0m, current.Label);
        }

        if (expected <= 0m && recognized > 0m)
        {
            // Un cero puede ser una corrección legítima del proporcional Buk o el inicio del
            // aniversario. Si las truncas vienen de la apertura, se protege y se deriva a revisión.
            var apertureTruncas = await db.VacationMovements
                .AsNoTracking()
                .Where(movement => movement.EmployeeId == employeeId
                                   && movement.State == VacationMovementState.Vigente
                                   && movement.Bag == VacationMovementBag.Truncas
                                   && movement.ReferenceType == VacationMovementReference.Apertura
                                   && (movement.Period == current.Label || movement.EarningPeriodId == current.Label))
                .SumAsync(movement => movement.Days, cancellationToken);

            if (apertureTruncas > 0m)
            {
                return new VacationBukTruncasResult(
                    false, expected, recognized, 0m, current.Label,
                    RequiresReview: true,
                    ReviewReason: "Proporcional Buk en cero con truncas de apertura; reducción protegida hasta consolidar el período.");
            }
        }

        var delta = truncas.Delta;
        if (Math.Abs(delta) <= Tolerance)
            return new VacationBukTruncasResult(false, expected, recognized, 0m, current.Label);

        var postingKey = $"BukTruncas:{employeeId}:{vinculo}:{current.Label}:{expected:0.####}:{today:yyyy-MM-dd}";
        await movementService.RegistrarTruncaAjusteAsync(
            new VacationTruncaInput(
                employeeId,
                delta,
                current.Label,
                today,
                Reason: "Truncas Buk",
                CreatedBy: Actor,
                VinculoLaboralId: vinculo,
                EarningPeriodId: current.Label,
                PostingKey: postingKey,
                SourceSystem: VacationMovementSource.Buk,
                SourceRecordKey: $"BukTruncas:{current.Label}:{expected:0.####}"),
            cancellationToken);

        return new VacationBukTruncasResult(true, expected, recognized, delta, current.Label);
    }

    /// <summary>
    /// Reconocimiento y diferencia de truncas contra la evidencia C3/Buk. Es la regla compartida
    /// que usan la sincronización, la regularización y las pruebas de equivalencia. El llamador
    /// decide cómo y dónde persistir el delta; aquí no se escribe.
    /// </summary>
    internal static VacationTruncasDelta Compute(
        IEnumerable<VacationMovement> movements,
        string? vinculo,
        string period,
        decimal expected,
        bool includeNullVinculo)
    {
        ArgumentNullException.ThrowIfNull(movements);
        var recognized = Round(movements
            .Where(movement => string.Equals(movement.Period, period, StringComparison.OrdinalIgnoreCase)
                               || string.Equals(movement.EarningPeriodId, period, StringComparison.OrdinalIgnoreCase))
            .Where(movement => includeNullVinculo
                ? string.IsNullOrWhiteSpace(movement.VinculoLaboralId)
                  || string.Equals(movement.VinculoLaboralId.Trim(), vinculo, StringComparison.OrdinalIgnoreCase)
                : string.Equals(movement.VinculoLaboralId?.Trim(), vinculo, StringComparison.OrdinalIgnoreCase))
            .Where(VacationTruncasRecognition.IsRecognizedTrunca)
            .Sum(movement => movement.Days));

        return new VacationTruncasDelta(Round(expected), recognized, Round(expected - recognized));
    }

    internal static async Task<VacationTruncasDelta> ComputeDeltaAsync(
        IbrDbContext db,
        int employeeId,
        string? vinculo,
        string period,
        decimal expected,
        bool includeNullVinculo,
        CancellationToken cancellationToken)
    {
        var movements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente
                               && (movement.Period == period || movement.EarningPeriodId == period))
            .ToListAsync(cancellationToken);

        return Compute(movements, vinculo, period, expected, includeNullVinculo);
    }

    /// <summary>
    /// Construye el asiento de actualización de truncas con la misma forma que usa la
    /// regularización: la diferencia es una actualización del derecho informado por Buk, no un
    /// nuevo cálculo de devengo. No guarda; el llamador controla la transacción y la idempotencia.
    /// </summary>
    internal static VacationMovement BuildAdjustment(
        int employeeId,
        string? vinculo,
        string period,
        decimal days,
        DateOnly date,
        DateTime createdAt,
        string actor,
        string reason,
        string postingKey,
        string sourceSystem,
        string sourceRecordKey) =>
        new()
        {
            EmployeeId = employeeId,
            Type = VacationMovementType.Truncas,
            Bag = VacationMovementBag.Truncas,
            Period = period,
            Date = date,
            Days = days,
            ReferenceType = VacationMovementReference.Manual,
            Reason = reason,
            State = VacationMovementState.Vigente,
            CreatedBy = actor,
            CreatedAt = createdAt,
            VinculoLaboralId = vinculo,
            EarningPeriodId = period,
            PostingKey = postingKey,
            SourceSystem = sourceSystem,
            SourceRecordKey = sourceRecordKey,
        };

    private static string Label(DateOnly start) => $"{start.Year}-{start.Year + 1}";

    private static decimal Round(decimal value) =>
        decimal.Round(value, 4, MidpointRounding.AwayFromZero);
}

internal sealed record VacationTruncasDelta(decimal Expected, decimal Recognized, decimal Delta);

internal sealed record VacationBukTruncasResult(
    bool Posted,
    decimal Expected,
    decimal PreviouslyRecognized,
    decimal Delta,
    string? Period,
    bool RequiresReview = false,
    string? ReviewReason = null)
{
    public static readonly VacationBukTruncasResult Empty = new(false, 0m, 0m, 0m, null);
}
