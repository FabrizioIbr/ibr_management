using Ibr.Application.Auth;
using Ibr.Application.Ceses;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Cierre de aniversario integrado al Ledger V2. Reutiliza la evidencia ya persistida
/// (movimientos por vínculo y <c>EarningPeriodId</c>) y el cierre idempotente de
/// <see cref="IVacationMovementService"/>; no muta movimientos legacy ni convierte truncas en sitio.
/// </summary>
internal static class VacationPeriodCloseV2
{
    private const string Actor = "Sincronización Buk";
    private const string RuleVersion = "sync-v1";

    public static async Task<VacationPeriodCloseV2Result> ApplyAsync(
        IbrDbContext db,
        IVacationMovementService movementService,
        int employeeId,
        DateOnly today,
        DateTime now,
        CancellationToken cancellationToken = default,
        IReadOnlySet<string>? targetEarningPeriodIds = null)
    {
        var employee = await db.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == employeeId, cancellationToken);
        if (employee is null) return VacationPeriodCloseV2Result.Empty;

        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => period.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);

        var anchor = VacationPeriodResolver.ResolveAnchor(employee.HireDate, employeePeriods);
        if (anchor is null) return VacationPeriodCloseV2Result.Empty;

        var periods = VacationPeriodResolver.Generate(anchor.Value, today, extraFuture: 0);
        var current = periods.LastOrDefault();
        if (current is null) return VacationPeriodCloseV2Result.Empty;

        // Revisión acotada al período que se cierra: una baja histórica de otro período no impide
        // cerrar/regularizar el período actual con evidencia válida.
        if (await VacationOpeningReviewPolicy.IsBlockedForPeriodAsync(
                db, employeeId, null, current.Label, cancellationToken))
            return VacationPeriodCloseV2Result.Empty with { SkippedByConfidence = 1 };

        var completed = periods.Where(period => period.Index < current.Index).ToList();
        if (completed.Count == 0) return VacationPeriodCloseV2Result.Empty;

        var movements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente
                               && movement.ReferenceType != VacationMovementReference.Cierre)
            .ToListAsync(cancellationToken);

        var groups = movements
            .Select(movement => new
            {
                Movement = movement,
                Period = ResolveCompletedPeriod(movement, completed),
            })
            .Where(item => item.Period is not null
                           && !string.IsNullOrWhiteSpace(item.Movement.VinculoLaboralId)
                           && !string.IsNullOrWhiteSpace(item.Movement.EarningPeriodId)
                           && (targetEarningPeriodIds is null
                               || targetEarningPeriodIds.Contains(item.Movement.EarningPeriodId.Trim())))
            .GroupBy(item => new
            {
                Vinculo = item.Movement.VinculoLaboralId!.Trim(),
                EarningPeriodId = item.Movement.EarningPeriodId!.Trim(),
                Period = item.Period!,
            })
            .ToList();

        var closedPeriods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var closed = 0;
        var warnings = new List<string>();

        foreach (var group in groups)
        {
            var recognized = RecognizedRights(group.Select(item => item.Movement));
            var truncas = RecognizedTruncas(group.Select(item => item.Movement));
            if (recognized <= 0m && truncas <= 0m) continue;

            var existing = await db.VacationClosures
                .AsNoTracking()
                .AnyAsync(closure => closure.EmployeeId == employeeId
                                     && closure.VinculoLaboralId == group.Key.Vinculo
                                     && closure.Period == group.Key.Period.Label,
                    cancellationToken);
            if (existing)
            {
                closedPeriods.Add(group.Key.Period.Label);
                continue;
            }

            var targetEvidence = await TargetRightEvidenceAsync(
                db, employeeId, group.Key.Period, recognized, cancellationToken, group.Key.Vinculo);
            if (targetEvidence.Conflict is not null)
            {
                warnings.Add($"{group.Key.Vinculo}/{group.Key.Period.Label}: {targetEvidence.Conflict}");
                continue;
            }

            if (!targetEvidence.HasEvidence)
            {
                warnings.Add(
                    $"{group.Key.Vinculo}/{group.Key.Period.Label}: derecho consolidado Buk aún no disponible; " +
                    "cierre provisional omitido (no se reducen truncas ni derechos).");
                continue;
            }

            var target = targetEvidence.Target;
            var prefix = $"AutoClose:{group.Key.Vinculo}:{group.Key.EarningPeriodId}:{RuleVersion}";
            try
            {
                await movementService.RegistrarCierrePeriodoAsync(
                    new VacationEarningCloseCommand(
                        employeeId,
                        group.Key.Vinculo,
                        group.Key.EarningPeriodId,
                        group.Key.Period.Label,
                        target,
                        recognized,
                        ConsumedDays: 0m,
                        group.Key.Period.End,
                        Actor,
                        RuleVersion,
                        FuturePeriod: current.Label,
                        PostingKeyPrefix: prefix),
                    cancellationToken);

                closedPeriods.Add(group.Key.Period.Label);
                closed++;
            }
            catch (InvalidOperationException exception)
            {
                warnings.Add(
                    $"{group.Key.Vinculo}/{group.Key.Period.Label}: {exception.Message}");
            }
        }

        if (closedPeriods.Count > 0)
            await EnsureCurrentPeriodRowsAsync(db, employeeId, current, now, cancellationToken);

        return new VacationPeriodCloseV2Result(closedPeriods, closed, 0, warnings);
    }

    private static VacationLaborPeriod? ResolveCompletedPeriod(
        VacationMovement movement,
        IReadOnlyList<VacationLaborPeriod> completed)
    {
        var byPeriod = completed.FirstOrDefault(period =>
            string.Equals(period.Label, movement.Period, StringComparison.OrdinalIgnoreCase));
        if (byPeriod is not null) return byPeriod;

        return completed.FirstOrDefault(period =>
            string.Equals(period.Label, movement.EarningPeriodId, StringComparison.OrdinalIgnoreCase));
    }

    private static decimal RecognizedRights(IEnumerable<VacationMovement> movements)
    {
        var list = movements.ToList();
        var aperture = list
            .Where(movement => movement.ReferenceType == VacationMovementReference.Apertura)
            .ToList();
        var regular = list
            .Where(movement => movement.ReferenceType != VacationMovementReference.Apertura)
            .ToList();

        var regularRights = regular
            .Where(movement => movement.Type is VacationMovementType.Devengo
                or VacationMovementType.Truncas
                or VacationMovementType.Ajuste)
            .Sum(movement => movement.Days);

        var apertureRights = aperture
            .Where(movement => IsComponent(movement.SourceRecordKey, VacationOpeningComponent.Derechos)
                               || IsComponent(movement.SourceRecordKey, VacationOpeningComponent.Truncas))
            .Sum(movement => movement.Days);

        return Round(Math.Max(0m, regularRights + apertureRights));
    }

    private static decimal RecognizedTruncas(IEnumerable<VacationMovement> movements) =>
        Round(Math.Max(0m, VacationTruncasRecognition.SumRecognized(movements)));

    internal static async Task<decimal> TargetRightAsync(
        IbrDbContext db,
        int employeeId,
        VacationLaborPeriod period,
        decimal fallback,
        CancellationToken cancellationToken) =>
        (await TargetRightEvidenceAsync(db, employeeId, period, fallback, cancellationToken)).Target;

    internal static async Task<VacationTargetRightEvidence> TargetRightEvidenceAsync(
        IbrDbContext db,
        int employeeId,
        VacationLaborPeriod period,
        decimal fallback,
        CancellationToken cancellationToken,
        string? expectedVinculoLaboralId = null)
    {
        if (!string.IsNullOrWhiteSpace(expectedVinculoLaboralId))
        {
            var employee = await db.Employees.AsNoTracking()
                .FirstOrDefaultAsync(item => item.EmployeeId == employeeId, cancellationToken);
            var periods = await db.EmployeePeriods.AsNoTracking()
                .Where(item => item.EmployeeId == employeeId)
                .ToListAsync(cancellationToken);
            if (employee is null)
                return new VacationTargetRightEvidence(0m, false, "No se pudo resolver el vínculo laboral del empleado.");

            try
            {
                var links = VacationLaborLinkResolver.Resolve(employee, periods);
                var periodLink = VacationLaborLinkResolver.ResolveForDate(links, period.Start);
                if (periodLink is null || !string.Equals(periodLink.VinculoLaboralId,
                        expectedVinculoLaboralId, StringComparison.OrdinalIgnoreCase))
                    return new VacationTargetRightEvidence(0m, false,
                        $"El período {period.Label} no corresponde inequívocamente al vínculo {expectedVinculoLaboralId}.");
            }
            catch (InvalidOperationException exception)
            {
                return new VacationTargetRightEvidence(0m, false, exception.Message);
            }
        }

        var definitions = await db.VacationDefinitions
            .AsNoTracking()
            .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);

        var persisted = await db.PeriodosApiBuk
            .AsNoTracking()
            .Where(row => row.EmployeeId == employeeId
                          && row.PeriodStartDate >= period.Start.AddDays(-1)
                          && row.PeriodStartDate <= period.Start.AddDays(1)
                          && !row.IsProportional
                          && !row.Compensated
                          && row.EarnedDays > 0m)
            .ToListAsync(cancellationToken);

        var pending = db.ChangeTracker
            .Entries<VacationApiBuk>()
            .Where(entry => entry.State == EntityState.Added
                            && entry.Entity.EmployeeId == employeeId
                            && entry.Entity.PeriodStartDate >= period.Start.AddDays(-1)
                            && entry.Entity.PeriodStartDate <= period.Start.AddDays(1)
                            && !entry.Entity.IsProportional
                            && !entry.Entity.Compensated
                            && entry.Entity.EarnedDays > 0m)
            .Select(entry => entry.Entity)
            .ToList();

        return EvaluateTargetRightEvidence(period, definitions, persisted.Concat(pending));
    }

    internal static VacationTargetRightEvidence EvaluateTargetRightEvidence(
        VacationLaborPeriod period,
        IReadOnlyDictionary<int, VacationDefinition> definitions,
        IEnumerable<VacationApiBuk> source)
    {
        // El derecho anual solo se compone de la bolsa Legales normal. Las vencidas y las
        // truncas son bolsas separadas y no pueden sumarse como un segundo derecho anual.
        var rows = source.ToList();
        var candidates = rows
            .Where(row => row.PeriodStartDate >= period.Start.AddDays(-1)
                          && row.PeriodStartDate <= period.Start.AddDays(1)
                          && IsAnnualLegal(row.VacationDefinitionId, row.IsProportional, row.Compensated, row.EarnedDays, definitions)
                          && (row.PeriodEndDate is null
                              || (row.PeriodEndDate >= period.End.AddDays(-1)
                                  && row.PeriodEndDate <= period.End.AddDays(1))))
            .ToList();

        // earned_vacations no expone VinculoLaboralId. Para no asignar evidencia a dos
        // aniversarios cercanos, aceptamos una sola fila ordinaria dentro de la ventana
        // explícita ±1 día; duplicidad o dos definiciones candidatas es conflicto.
        if (candidates.Count > 1)
            return new VacationTargetRightEvidence(0m, false,
                $"Hay {candidates.Count} filas ordinarias earned_vacations en la ventana de aniversario ±1 día; evidencia ambigua.");

        var target = candidates.Sum(row => row.EarnedDays);

        return new VacationTargetRightEvidence(target > 0m ? Round(target) : 0m, target > 0m);
    }

    private static bool IsAnnualLegal(
        int? definitionId,
        bool isProportional,
        bool compensated,
        decimal earnedDays,
        IReadOnlyDictionary<int, VacationDefinition> definitions) =>
        earnedDays > 0m
        && !isProportional
        && !compensated
        && (definitionId is not { } definitionKey
            || definitions.GetValueOrDefault(definitionKey)?.EsNoVencible != true)
        && string.Equals(
            BukDefinitionBag.Of(
                definitionId,
                isProportional,
                definitionId is { } id ? definitions.GetValueOrDefault(id) : null),
            BukDefinitionBag.Legales,
            StringComparison.Ordinal);

    private static async Task EnsureCurrentPeriodRowsAsync(
        IbrDbContext db,
        int employeeId,
        VacationLaborPeriod current,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var existing = await db.LedgerFinales
            .Where(row => row.EmployeeId == employeeId && row.Period == current.Label && row.IsCurrent)
            .Select(row => row.BagType)
            .ToListAsync(cancellationToken);

        var pending = db.ChangeTracker
            .Entries<VacationLedgerFinal>()
            .Where(entry => entry.State == EntityState.Added
                            && entry.Entity.EmployeeId == employeeId
                            && entry.Entity.Period == current.Label)
            .Select(entry => entry.Entity.BagType)
            .ToList();

        var bags = existing.Concat(pending).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // La fila de período debe nacer con identidad contable (vínculo + período de devengo);
        // de lo contrario quedan placeholders sin identidad que luego bloquean la proyección.
        var vinculoLaboralId = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent && row.VinculoLaboralId != null)
            .Select(row => row.VinculoLaboralId)
            .FirstOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(vinculoLaboralId))
        {
            var employee = await db.Employees
                .AsNoTracking()
                .FirstOrDefaultAsync(item => item.EmployeeId == employeeId, cancellationToken);
            if (employee?.HireDate is { } hireDate)
                vinculoLaboralId = CesesClaves.VinculoLaboralId(employeeId, hireDate);
        }

        if (!bags.Contains(VacationLedgerCategory.Legales))
        {
            db.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = employeeId,
                Period = current.Label,
                PeriodStartDate = current.Start,
                PeriodEndDate = current.End,
                MaxUseDate = current.End.AddYears(1),
                BagType = VacationLedgerCategory.Legales,
                IsCurrent = true,
                CalculatedAt = now,
                VinculoLaboralId = vinculoLaboralId,
                EarningPeriodId = current.Label,
            });
        }

        if (!bags.Contains(VacationLedgerCategory.LegalesVencidas))
        {
            db.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = employeeId,
                Period = current.Label,
                PeriodStartDate = current.Start,
                PeriodEndDate = current.End,
                MaxUseDate = current.End.AddYears(1),
                BagType = VacationLedgerCategory.LegalesVencidas,
                IsCurrent = true,
                CalculatedAt = now,
                VinculoLaboralId = vinculoLaboralId,
                EarningPeriodId = current.Label,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static bool IsComponent(string? value, string component) =>
        string.Equals(value?.Trim(), component, StringComparison.OrdinalIgnoreCase);

    private static decimal Round(decimal value) =>
        decimal.Round(value, 4, MidpointRounding.AwayFromZero);
}

internal sealed record VacationTargetRightEvidence(decimal Target, bool HasEvidence, string? Conflict = null);

internal sealed record VacationPeriodCloseV2Result(
    IReadOnlySet<string> ClosedPeriods,
    int Closed,
    int SkippedByConfidence,
    IReadOnlyList<string> Warnings)
{
    public static readonly VacationPeriodCloseV2Result Empty =
        new(new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0, 0, []);
}

/// <summary>Guard interno para el cierre disparado por un proceso de sistema, no por la UI.</summary>
internal sealed class VacationSystemWriteGuard : IImpersonationWriteGuard
{
    public static readonly VacationSystemWriteGuard Instance = new();

    public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(true);

    public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
