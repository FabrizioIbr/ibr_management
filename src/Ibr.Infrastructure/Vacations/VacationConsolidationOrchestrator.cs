using Ibr.Application.Auth;
using Ibr.Application.Buk;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Vacations;

/// <summary>Ejecuta solo consultas y cierres que ya son candidatos según el seguimiento local.</summary>
internal sealed class VacationConsolidationOrchestrator(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    VacationSyncService feedPersistence,
    VacationConsolidationStateService stateService,
    IVacationBukFeedCoordinator feedCoordinator,
    IVacationMovementService movementService,
    TimeProvider clock,
    ILogger<VacationConsolidationOrchestrator> logger,
    IOptions<VacationConsolidationOptions> options,
    VacationFractionationPolicyService? fractionationPolicyService = null) : IVacationConsolidationOrchestrator
{
    public async Task<VacationConsolidationRunResult> RunAsync(
        int connectionId,
        int? integrationRunId = null,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<int>? employeeIds = null)
    {
        await VacationSystemWriteGuard.Instance.EnsureCanWriteAsync(cancellationToken);
        var selectedEmployeeIds = employeeIds?.Distinct().Order().ToArray();
        if (selectedEmployeeIds is { Length: 0 })
            return new VacationConsolidationRunResult(0, 0, 0, 0, 0);
        if (selectedEmployeeIds is not null && selectedEmployeeIds.Any(id => id <= 0))
            throw new ArgumentOutOfRangeException(nameof(employeeIds), "EmployeeIDs deben ser enteros mayores que cero.");
        if (options.Value.MaxBatchSize <= 0)
            throw new InvalidOperationException("Vacations:Consolidation:MaxBatchSize debe ser mayor que cero.");
        if (selectedEmployeeIds is not null && selectedEmployeeIds.Length > options.Value.MaxBatchSize)
            throw new ArgumentException($"El lote supera el máximo configurado de {options.Value.MaxBatchSize} EmployeeIDs.", nameof(employeeIds));

        var today = clock.PeruToday();
        var now = clock.UtcStamp();
        var discovered = await DiscoverCandidatesAsync(today, selectedEmployeeIds, cancellationToken);
        foreach (var candidate in discovered)
            await stateService.EnsurePendingAsync(candidate.EmployeeId, candidate.VinculoLaboralId,
                candidate.EarningPeriodId, candidate.AnniversaryDate, cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var due = await db.VacationConsolidationTrackings
            .Where(row => (row.Status == VacationConsolidationTrackingStatus.PendingEvidence
                           || row.Status == VacationConsolidationTrackingStatus.PendingConvalidation)
                          && (row.NextCheckAt == null || row.NextCheckAt <= now
                              // Un cierre persistido con seguimiento pendiente es una interrupción
                              // incompleta: debe recuperarse en esta corrida aunque el backoff de
                              // consulta de evidencia todavía no haya vencido.
                              || (row.Status == VacationConsolidationTrackingStatus.PendingEvidence
                                  && db.VacationClosures.Any(closure =>
                                      closure.EmployeeId == row.EmployeeId
                                      && closure.VinculoLaboralId == row.VinculoLaboralId
                                      && closure.EarningPeriodId == row.EarningPeriodId
                                      && closure.Period == row.EarningPeriodId)))
                          && (selectedEmployeeIds == null || selectedEmployeeIds.Contains(row.EmployeeId)))
            .OrderBy(row => row.EmployeeId)
            .ThenBy(row => row.AnniversaryDate)
            .ToListAsync(cancellationToken);

        var queried = 0;
        var closed = 0;
        var validated = 0;
        var failed = 0;
        foreach (var group in due.GroupBy(row => row.EmployeeId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var lease = await feedCoordinator.EnterAsync(group.Key, cancellationToken);
            // La fila del lote pudo cambiar mientras esperábamos el bloqueo (otro flujo pudo
            // sincronizar y actualizar su rowversion). Refrescarla bajo el lock evita guardar
            // un snapshot stale y vuelve a validar si todavía corresponde consultar al empleado.
            var employeeTrackings = new List<VacationConsolidationTracking>();
            foreach (var tracking in group)
            {
                await db.Entry(tracking).ReloadAsync(cancellationToken);
                if (db.Entry(tracking).State == EntityState.Detached) continue;
                var isPending = tracking.Status is VacationConsolidationTrackingStatus.PendingEvidence
                    or VacationConsolidationTrackingStatus.PendingConvalidation;
                if (isPending) employeeTrackings.Add(tracking);
            }
            if (employeeTrackings.Count == 0) continue;
            var trackingIds = employeeTrackings.Select(row => row.Id).ToHashSet();
            try
            {
                // Una lectura completa por EmployeeID; el upsert de ApiBuk y la evidencia de
                // seguimiento se guardan juntos antes de invocar el motor contable.
                queried++;
                var hasFeed = await feedPersistence.FetchAndPersistConsolidationFeedAsync(
                    db, connectionId, group.Key, integrationRunId, trackingIds, cancellationToken);
                if (!hasFeed) continue;

                var pendingClose = employeeTrackings
                    .Where(row => row.Status == VacationConsolidationTrackingStatus.PendingEvidence)
                    .ToList();
                var recovered = await RecoverExistingClosuresAsync(db, pendingClose, today, cancellationToken);
                if (recovered > 0)
                {
                    await VacationOfficialLedgerProjection.SynchronizeAsync(
                        db, [group.Key], today, clock, cancellationToken, throwOnBlocked: true);
                }
                if (pendingClose.Count > recovered)
                {
                    var closeResult = await VacationPeriodCloseV2.ApplyAsync(
                        db, movementService, group.Key, today, now, cancellationToken,
                        pendingClose.Where(row => row.Status == VacationConsolidationTrackingStatus.PendingEvidence)
                            .Select(row => row.EarningPeriodId).ToHashSet(StringComparer.OrdinalIgnoreCase));
                    closed += closeResult.Closed;
                    if (closeResult.Closed > 0)
                    {
                        await VacationOfficialLedgerProjection.SynchronizeAsync(
                            db, [group.Key], today, clock, cancellationToken, throwOnBlocked: true);
                    }

                    // Recupera los seguimientos si el cierre se guardó y el proceso se interrumpió
                    // antes de actualizar el estado. La identidad incluye empleado, vínculo y año.
                    var afterClose = await db.VacationConsolidationTrackings
                        .Where(row => trackingIds.Contains(row.Id)
                                      && row.Status == VacationConsolidationTrackingStatus.PendingEvidence)
                        .ToListAsync(cancellationToken);
                    recovered += await RecoverExistingClosuresAsync(db, afterClose, today, cancellationToken);
                }

                if (fractionationPolicyService is not null)
                {
                    var consolidatedPeriods = await db.VacationConsolidationTrackings.AsNoTracking()
                        .Where(row => trackingIds.Contains(row.Id)
                                      && row.ClosureId != null
                                      && (row.Status == VacationConsolidationTrackingStatus.PendingConvalidation
                                          || row.Status == VacationConsolidationTrackingStatus.Validated))
                        .Select(row => row.EarningPeriodId)
                        .Distinct()
                        .ToListAsync(cancellationToken);
                    if (consolidatedPeriods.Count > 0)
                    {
                        try
                        {
                            var adoptionResults = await fractionationPolicyService.AdoptNewlyConsolidatedPeriodsAsync(
                                group.Key, consolidatedPeriods, cancellationToken);
                            foreach (var outcome in adoptionResults.Where(row => row.Status is "Revision" or "Conflicto"))
                                logger.LogWarning(
                                    "No se adoptó automáticamente la política 7-8-15 para EmployeeID {EmployeeId}, " +
                                    "período {EarningPeriodId}: {Detail}",
                                    group.Key, outcome.EarningPeriodId, outcome.Detail);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception exception)
                        {
                            logger.LogWarning(exception,
                                "El cierre de EmployeeID {EmployeeId} quedó correcto, pero no se pudo evaluar la adopción 7-8-15.",
                                group.Key);
                        }
                    }
                }

                validated += employeeTrackings.Count(row =>
                    db.VacationConsolidationTrackings.Local.FirstOrDefault(local => local.Id == row.Id)?.Status
                    == VacationConsolidationTrackingStatus.Validated);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                failed++;
                logger.LogError(exception,
                    "Falló el ciclo de consolidación vacacional para EmployeeID {EmployeeId}; el lote continuará.",
                    group.Key);
                await stateService.RecordQueryAsync(db, group.Key, feed: null,
                    VacationConsolidationEvidenceResult.QueryError, isComplete: false, integrationRunId,
                    exception.Message, cancellationToken, trackingIds);
            }
        }

        return new VacationConsolidationRunResult(
            due.Count, queried, closed, validated, failed);
    }

    private async Task<IReadOnlyList<Candidate>> DiscoverCandidatesAsync(
        DateOnly today,
        IReadOnlyCollection<int>? selectedEmployeeIds,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employeeQuery = db.Employees
            .Where(row => row.HireDate != null && (row.FechaCese == null || row.FechaCese > today));
        if (selectedEmployeeIds is not null)
            employeeQuery = employeeQuery.Where(row => selectedEmployeeIds.Contains(row.EmployeeId));
        var employees = await employeeQuery
            .ToListAsync(cancellationToken);
        var candidates = new List<Candidate>();
        foreach (var employee in employees)
        {
            var employeePeriods = await db.EmployeePeriods.AsNoTracking()
                .Where(row => row.EmployeeId == employee.EmployeeId)
                .ToListAsync(cancellationToken);
            var anchor = VacationPeriodResolver.ResolveAnchor(employee.HireDate, employeePeriods);
            if (anchor is null) continue;
            var completed = VacationPeriodResolver.Generate(anchor.Value, today, extraFuture: 0)
                .Where(period => period.End < today)
                .ToList();
            if (completed.Count == 0) continue;

            IReadOnlyList<VacationLaborLink> links;
            try { links = VacationLaborLinkResolver.Resolve(employee, employeePeriods); }
            catch (InvalidOperationException exception)
            {
                logger.LogWarning(exception, "No se generan candidatos por vínculos ambiguos para EmployeeID {EmployeeId}.", employee.EmployeeId);
                continue;
            }
            var movements = await db.VacationMovements.AsNoTracking()
                .Where(row => row.EmployeeId == employee.EmployeeId
                              && row.State == VacationMovementState.Vigente
                              && row.ReferenceType != VacationMovementReference.Cierre)
                .ToListAsync(cancellationToken);
            foreach (var period in completed)
            {
                var link = VacationLaborLinkResolver.ResolveForDate(links, period.Start);
                if (link is null) continue;
                var hasRelevantMovement = movements.Any(movement =>
                    string.Equals(movement.VinculoLaboralId, link.VinculoLaboralId, StringComparison.OrdinalIgnoreCase)
                    && (string.Equals(movement.EarningPeriodId, period.Label, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(movement.Period, period.Label, StringComparison.OrdinalIgnoreCase))
                    && (movement.Type is VacationMovementType.Devengo or VacationMovementType.Truncas
                        || movement.ReferenceType == VacationMovementReference.Apertura));
                if (!hasRelevantMovement) continue;
                var hasClosure = await db.VacationClosures.AsNoTracking().AnyAsync(row =>
                    row.EmployeeId == employee.EmployeeId
                    && row.VinculoLaboralId == link.VinculoLaboralId
                    && row.Period == period.Label, cancellationToken);
                var hasTracking = await db.VacationConsolidationTrackings.AsNoTracking().AnyAsync(row =>
                    row.EmployeeId == employee.EmployeeId
                    && row.VinculoLaboralId == link.VinculoLaboralId
                    && row.EarningPeriodId == period.Label, cancellationToken);
                if (!hasClosure && !hasTracking)
                    candidates.Add(new Candidate(employee.EmployeeId, link.VinculoLaboralId, period.Label, period.Start));
            }
        }
        return candidates;
    }

    private async Task<int> RecoverExistingClosuresAsync(
        IbrDbContext db,
        IReadOnlyCollection<VacationConsolidationTracking> trackings,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var recovered = 0;
        foreach (var tracking in trackings)
        {
            var closure = await db.VacationClosures.FirstOrDefaultAsync(row =>
                row.EmployeeId == tracking.EmployeeId
                && row.VinculoLaboralId == tracking.VinculoLaboralId
                && row.EarningPeriodId == tracking.EarningPeriodId
                && row.Period == tracking.EarningPeriodId, cancellationToken);
            if (closure is null) continue;

            await stateService.MarkConsolidatedAsync(db, tracking.EmployeeId, tracking.VinculoLaboralId,
                tracking.EarningPeriodId, closure.Id,
                closure.ClosedAt == default ? today : DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
                    DateTime.SpecifyKind(closure.ClosedAt, DateTimeKind.Utc),
                    TimeZoneInfo.FindSystemTimeZoneById("America/Lima"))), cancellationToken);
            if (tracking.Status == VacationConsolidationTrackingStatus.PendingConvalidation) recovered++;
        }
        return recovered;
    }

    private sealed record Candidate(int EmployeeId, string VinculoLaboralId, string EarningPeriodId, DateOnly AnniversaryDate);
}
