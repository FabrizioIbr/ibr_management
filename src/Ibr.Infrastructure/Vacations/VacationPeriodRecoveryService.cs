using Ibr.Application.Ceses;
using Ibr.Application.Buk;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Recupera un período anual cuyo derecho ya estaba parcialmente reconocido en el Ledger, pero que
/// quedó bloqueado por una reducción Buk de truncas a cero antes de que llegara el consolidado.
/// Solo actúa con aprobación explícita del movimiento anómalo y reutiliza reverso + cierre V2.
/// No contiene reglas por EmployeeID ni repara cualquier trunca negativa de forma masiva.
/// </summary>
public sealed class VacationPeriodRecoveryService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    VacationMovementService movementService,
    TimeProvider clock,
    IVacationBukFeedCoordinator? feedCoordinator = null)
{
    private const decimal Tolerance = 0.00005m;

    public async Task<VacationPeriodRecoveryDiagnostic> DiagnoseAsync(
        int employeeId,
        string period,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await DiagnoseAsync(db, employeeId, period, cancellationToken);
    }

    /// <summary>
    /// Persiste una única evidencia consolidada validada previamente contra Buk, sin ejecutar
    /// sincronización ordinaria, cierre ni proyección. Solo toca la fila de ese empleado/período.
    /// </summary>
    public async Task<VacationConsolidatedEvidenceResult> PersistConsolidatedEvidenceAsync(
        VacationConsolidatedEvidenceInput input,
        CancellationToken cancellationToken = default)
    {
        if (input.EmployeeId <= 0)
            throw new InvalidOperationException("La evidencia exige un EmployeeID.");
        if (input.VacationDefinitionId <= 0)
            throw new InvalidOperationException("La evidencia exige una definición Buk.");
        if (input.EarnedDays <= 0m)
            throw new InvalidOperationException("La evidencia consolidada debe tener días mayores que cero.");

        await VacationSystemWriteGuard.Instance.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var feedLease = feedCoordinator is null
            ? null
            : await feedCoordinator.EnterAsync(input.EmployeeId, cancellationToken);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable, cancellationToken);
            try
            {
                var employeeExists = await db.Employees
                    .AsNoTracking()
                    .AnyAsync(row => row.EmployeeId == input.EmployeeId, cancellationToken);
                if (!employeeExists)
                    throw new InvalidOperationException($"No existe el colaborador {input.EmployeeId}.");

                var row = await db.PeriodosApiBuk
                    .FirstOrDefaultAsync(candidate => candidate.EmployeeId == input.EmployeeId
                                                      && candidate.VacationDefinitionId == input.VacationDefinitionId
                                                      && candidate.PeriodStartDate == input.PeriodStartDate
                                                      && !candidate.IsProportional
                                                      && !candidate.Compensated,
                        cancellationToken);

                var status = row is null
                    ? VacationConsolidatedEvidenceStatus.Inserted
                    : VacationConsolidatedEvidenceStatus.AlreadyPresent;
                if (row is null)
                {
                    row = new VacationApiBuk
                    {
                        EmployeeId = input.EmployeeId,
                        VacationDefinitionId = input.VacationDefinitionId,
                        PeriodStartDate = input.PeriodStartDate,
                        IsProportional = false,
                        Compensated = false,
                    };
                    db.PeriodosApiBuk.Add(row);
                }
                else if (row.EarnedDays != input.EarnedDays
                         || row.EarnedAt != input.EarnedAt
                         || row.ExpirationDate != input.ExpirationDate)
                {
                    status = VacationConsolidatedEvidenceStatus.Updated;
                }

                row.PeriodEndDate = input.PeriodStartDate.AddYears(1).AddDays(-1);
                row.EarnedDays = input.EarnedDays;
                row.EarnedAt = input.EarnedAt;
                row.ExpirationDate = input.ExpirationDate;
                row.SyncedAt = clock.UtcStamp();

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new VacationConsolidatedEvidenceResult(status, row.Id);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<VacationPeriodRecoveryResult> ApplyAsync(
        int employeeId,
        string period,
        int approvedMovementId,
        string actor,
        CancellationToken cancellationToken = default)
    {        if (string.IsNullOrWhiteSpace(actor))
            throw new InvalidOperationException("La recuperación exige un actor aprobador.");
        if (approvedMovementId <= 0)
            throw new InvalidOperationException("La recuperación exige un MovimientoID aprobado.");

        await VacationSystemWriteGuard.Instance.EnsureCanWriteAsync(cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var feedLease = feedCoordinator is null
            ? null
            : await feedCoordinator.EnterAsync(employeeId, cancellationToken);
        var diagnostic = await DiagnoseAsync(db, employeeId, period, cancellationToken);
        if (diagnostic.Status == VacationPeriodRecoveryStatus.AlreadyComplete)
            return new VacationPeriodRecoveryResult(
                diagnostic.Status, diagnostic.ExistingReversalId, diagnostic.ExistingClosureId, diagnostic.Detail);
        if (diagnostic.Status != VacationPeriodRecoveryStatus.Recoverable)
            return new VacationPeriodRecoveryResult(
                diagnostic.Status, diagnostic.ExistingReversalId, diagnostic.ExistingClosureId, diagnostic.Detail);
        if (diagnostic.AnomalousMovementId != approvedMovementId)
        {
            return new VacationPeriodRecoveryResult(
                VacationPeriodRecoveryStatus.Ambiguous,
                diagnostic.ExistingReversalId,
                diagnostic.ExistingClosureId,
                $"El movimiento aprobado {approvedMovementId} no es el candidato diagnosticado " +
                $"{diagnostic.AnomalousMovementId}.");
        }

        var execution = await movementService.RecuperarPeriodoParcialAsync(
            employeeId,
            diagnostic.VinculoLaboralId!,
            period,
            period,
            approvedMovementId,
            diagnostic.TargetRight,
            actor,
            clock.PeruToday(),
            cancellationToken);

        return new VacationPeriodRecoveryResult(
            VacationPeriodRecoveryStatus.Applied,
            execution.ReversalMovementId,
            execution.ClosureId,
            $"Reverso aplicado y período cerrado de forma atómica con {diagnostic.TargetRight:0.##} días de derecho.");
    }

    private async Task<VacationPeriodRecoveryDiagnostic> DiagnoseAsync(
        IbrDbContext db,
        int employeeId,
        string period,
        CancellationToken cancellationToken)
    {
        var employee = await db.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.EmployeeId == employeeId, cancellationToken);
        if (employee?.HireDate is not { } hireDate)
            return NotFound(employeeId, period, "No existe el colaborador o no tiene fecha de ingreso.");

        var vinculo = CesesClaves.VinculoLaboralId(employeeId, hireDate);
        var movements = await db.VacationMovements
            .AsNoTracking()
            .Where(row => row.EmployeeId == employeeId
                          && row.State == VacationMovementState.Vigente
                          && (row.Period == period || row.EarningPeriodId == period))
            .ToListAsync(cancellationToken);
        var closure = await db.VacationClosures
            .AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.Period == period)
            .OrderByDescending(row => row.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var anomaly = movements
            .Where(row => string.Equals(row.VinculoLaboralId?.Trim(), vinculo, StringComparison.OrdinalIgnoreCase)
                          && string.Equals(row.Bag, VacationMovementBag.Truncas, StringComparison.Ordinal)
                          && row.Days < 0m
                          && string.Equals(row.SourceSystem, VacationMovementSource.Buk, StringComparison.Ordinal)
                          && row.SourceRecordKey?.StartsWith("BukTruncas:", StringComparison.Ordinal) == true
                          && row.ReversalOfMovementId is null)
            .ToList();
        var reversedIds = movements
            .Where(row => row.ReversalOfMovementId is not null)
            .Select(row => row.ReversalOfMovementId!.Value)
            .ToHashSet();
        anomaly = anomaly.Where(row => !reversedIds.Contains(row.Id)).ToList();

        var existingReversal = movements
            .Where(row => row.ReversalOfMovementId is not null && anomaly.Count == 0)
            .OrderByDescending(row => row.Id)
            .FirstOrDefault();

        if (anomaly.Count == 0)
        {
            return closure is not null
                ? new VacationPeriodRecoveryDiagnostic(
                    employeeId, vinculo, period, 0m, 0m, 0m, 0m, null, null,
                    existingReversal?.ReversalOfMovementId, closure.Id,
                    VacationPeriodRecoveryStatus.AlreadyComplete,
                    "El período ya tiene reverso y cierre.")
                : new VacationPeriodRecoveryDiagnostic(
                    employeeId, vinculo, period, 0m, 0m, 0m, 0m, null, null,
                    null, null, VacationPeriodRecoveryStatus.NotNeeded,
                    "No se encontró una reducción Buk de truncas pendiente de neutralizar.");
        }

        if (anomaly.Count > 1)
        {
            return new VacationPeriodRecoveryDiagnostic(
                employeeId, vinculo, period, 0m, 0m, 0m, 0m, null, null,
                null, closure?.Id, VacationPeriodRecoveryStatus.Ambiguous,
                $"Hay {anomaly.Count} reducciones Buk de truncas candidatas; requiere revisión manual.");
        }

        var laborPeriod = ResolvePeriod(period, hireDate);
        var recognizedFallback = movements
            .Where(row => row.ReferenceType != VacationMovementReference.Apertura
                          && row.Type is VacationMovementType.Devengo
                              or VacationMovementType.Truncas
                              or VacationMovementType.Ajuste)
            .Sum(row => row.Days);
        var evidence = await VacationPeriodCloseV2.TargetRightEvidenceAsync(
            db, employeeId, laborPeriod, recognizedFallback, cancellationToken, vinculo);
        if (!evidence.HasEvidence)
        {
            return new VacationPeriodRecoveryDiagnostic(
                employeeId, vinculo, period, 0m, 0m, 0m, -anomaly[0].Days, anomaly[0].Id, null,
                null, closure?.Id, VacationPeriodRecoveryStatus.InsufficientEvidence,
                evidence.Conflict ?? "No hay derecho consolidado Buk persistido para el período.");
        }

        if (closure is not null)
        {
            return new VacationPeriodRecoveryDiagnostic(
                employeeId, vinculo, period, evidence.Target, 0m, 0m, -anomaly[0].Days, anomaly[0].Id, null,
                null, closure.Id, VacationPeriodRecoveryStatus.Ambiguous,
                "Ya existe un cierre para el período; la reducción anómala requiere revisión específica.");
        }

        var apertureTruncas = movements
            .Where(row => row.ReferenceType == VacationMovementReference.Apertura
                          && string.Equals(row.SourceRecordKey, VacationOpeningComponent.Truncas, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Days);
        var reduction = Math.Abs(anomaly[0].Days);
        if (apertureTruncas <= 0m || Math.Abs(reduction - apertureTruncas) > Tolerance)
        {
            return new VacationPeriodRecoveryDiagnostic(
                employeeId, vinculo, period, evidence.Target, apertureTruncas, 0m, -anomaly[0].Days,
                anomaly[0].Id, null, null, closure?.Id, VacationPeriodRecoveryStatus.Ambiguous,
                $"La reducción {reduction:0.####} no coincide con el componente Truncas de apertura {apertureTruncas:0.####}.");
        }

        var consumed = movements
            .Where(row => row.Type == VacationMovementType.Goce)
            .Sum(row => -row.Days);
        var residual = decimal.Round(evidence.Target - apertureTruncas, 4, MidpointRounding.AwayFromZero);
        if (residual < 0m || consumed < 0m)
        {
            return new VacationPeriodRecoveryDiagnostic(
                employeeId, vinculo, period, evidence.Target, apertureTruncas, consumed, -anomaly[0].Days,
                anomaly[0].Id, null, null, closure?.Id, VacationPeriodRecoveryStatus.Ambiguous,
                "El derecho consolidado no cubre el componente ya reconocido; requiere revisión.");
        }

        return new VacationPeriodRecoveryDiagnostic(
            employeeId, vinculo, period, evidence.Target, apertureTruncas, consumed, -anomaly[0].Days,
            anomaly[0].Id, residual, null, closure?.Id, VacationPeriodRecoveryStatus.Recoverable,
            $"Neutralizar {reduction:0.##} en Truncas y reconocer {residual:0.##} en Legales.");
    }

    private static VacationLaborPeriod ResolvePeriod(string period, DateOnly hireDate)
    {
        var parts = period.Split('-');
        var start = parts.Length == 2 && int.TryParse(parts[0], out var year)
            ? new DateOnly(year, hireDate.Month, Math.Min(hireDate.Day, DateTime.DaysInMonth(year, hireDate.Month)))
            : hireDate;
        return new VacationLaborPeriod(
            start, start.AddYears(1).AddDays(-1), 0, period, IsFirst: false);
    }

    private static VacationPeriodRecoveryDiagnostic NotFound(int employeeId, string period, string detail) =>
        new(employeeId, null, period, 0m, 0m, 0m, 0m, null, null, null, null,
            VacationPeriodRecoveryStatus.NotFound, detail);
}

public static class VacationPeriodRecoveryStatus
{
    public const string Recoverable = "Recuperable";
    public const string Applied = "Aplicado";
    public const string AlreadyComplete = "YaCompletado";
    public const string NotNeeded = "NoRequerido";
    public const string PendingConsolidation = "PendienteConsolidacion";
    public const string InsufficientEvidence = "EvidenciaInsuficiente";
    public const string Ambiguous = "Ambiguedad";
    public const string NotFound = "NoEncontrado";
}

public sealed record VacationPeriodRecoveryDiagnostic(
    int EmployeeId,
    string? VinculoLaboralId,
    string Period,
    decimal TargetRight,
    decimal ApertureRights,
    decimal ConsumedDays,
    decimal AnomalousTruncasDays,
    int? AnomalousMovementId,
    decimal? ResidualToRecognize,
    int? ExistingReversalId,
    int? ExistingClosureId,
    string Status,
    string Detail);

public sealed record VacationPeriodRecoveryResult(
    string Status,
    int? ReversalMovementId,
    int? ClosureId,
    string Detail);

internal sealed record VacationPeriodRecoveryExecution(
    int ReversalMovementId,
    int? ClosureId,
    int ClosingMovements);

public sealed record VacationConsolidatedEvidenceInput(
    int EmployeeId,
    int VacationDefinitionId,
    DateOnly PeriodStartDate,
    decimal EarnedDays,
    DateOnly? EarnedAt,
    DateOnly? ExpirationDate);

public sealed record VacationConsolidatedEvidenceResult(
    string Status,
    int ApiPeriodoId);

public static class VacationConsolidatedEvidenceStatus
{
    public const string Inserted = "Insertado";
    public const string Updated = "Actualizado";
    public const string AlreadyPresent = "YaPresente";
}
