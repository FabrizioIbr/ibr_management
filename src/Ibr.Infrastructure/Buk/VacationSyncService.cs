using Ibr.Application.Buk;
using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace Ibr.Infrastructure.Buk;

internal sealed class VacationSyncService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IBukApiClient bukApiClient,
    IOptions<BukOptions> options,
    ILogger<VacationSyncService> logger,
    TimeProvider clock,
    IVacationMovementService? movementService = null,
    IOptions<VacationBukLedgerOptions>? bukLedger = null,
    IVacationBukLedgerPostingService? bukPosting = null,
    IVacationBukFeedCoordinator? feedCoordinator = null,
    VacationConsolidationStateService? consolidationState = null,
    IVacationDefinitionCache? definitionCache = null,
    FunctionalCacheRefreshSignal? cacheRefreshSignal = null) : IVacationSyncService
{
    /// <summary>Solicitudes por transacción para no bloquear <c>Solicitudes_Vacaciones</c> toda la corrida.</summary>
    private const int SaveBatchSize = 100;

    public Task<VacationSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default) =>
        SyncCoreAsync(connectionId, integrationRunId: null, cancellationToken);

    public Task<VacationSyncResult> SyncWithRunAsync(int connectionId, int? integrationRunId, CancellationToken cancellationToken = default) =>
        SyncCoreAsync(connectionId, integrationRunId, cancellationToken);

    private async Task<VacationSyncResult> SyncCoreAsync(int connectionId, int? integrationRunId, CancellationToken cancellationToken)
    {
        var syncWatch = Stopwatch.StartNew();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var localIds = (await db.Employees
                .Where(employee => employee.CompanyId == options.Value.CompanyId)
                .Select(employee => employee.EmployeeId)
                .ToListAsync(cancellationToken))
            .ToHashSet();

        var today = clock.PeruToday();
        var isFullPass = clock.PeruNow().Hour < 12;

        var eligibilityTimer = BeginStage("nómina local");
        var eligibility = await LoadLocalEligibilityAsync(db, today, cancellationToken);
        var targetIds = eligibility.Eligible;
        var eligibleEmployeeIds = targetIds.ToHashSet();
        var omittedFutureHires = eligibility.OmittedFutureHires;
        EndStage(
            eligibilityTimer,
            $"pasada {(isFullPass ? "completa" : "incremental")}; elegibles {targetIds.Count}; " +
            $"omitidos por ingreso futuro {omittedFutureHires.Count}.");

        var earnedTargetIds = isFullPass
            ? targetIds
            : await FindPolicyRefreshTargetsAsync(
                db,
                targetIds,
                today,
                await FindNewVinculoTargetsAsync(db, targetIds, cancellationToken),
                cancellationToken);
        if (!isFullPass)
        {
            logger.LogInformation(
                "Vacaciones: ciclo incremental; earned_vacations se leerá para {Count} colaborador(es) con vínculo nuevo, política por resolver o período por vencer.",
                earnedTargetIds.Count);
        }

        if (omittedFutureHires.Count > 0)
        {
            logger.LogInformation(
                "Vacaciones: ingresos futuros omitidos por elegibilidad: {Details}.",
                string.Join(", ", omittedFutureHires.Take(100).Select(item => $"{item.EmployeeId}@{item.HireDate:yyyy-MM-dd}")));
        }

        var closeService = movementService ?? new VacationMovementService(
            dbContextFactory, VacationSystemWriteGuard.Instance, clock);

        var employeeSync = await SyncEmployeesAsync(
            connectionId, earnedTargetIds, today, closeService, isFullPass, integrationRunId, cancellationToken);
        var periods = employeeSync.Periods;
        var ledgerUpdated = employeeSync.LedgerUpdated;
        var projectionIds = employeeSync.ProjectionIds;
        var failed = employeeSync.FailedIds.ToList();
        var projectionBlockedIds = new HashSet<int>();
        var processed = employeeSync.Processed;
        var ambiguousEmployeeIds = employeeSync.AmbiguousEmployeeIds;
        var emptyWithHistoryIds = employeeSync.EmptyWithHistoryIds;
        var requests = 0;

        var reconciliation = default(PlanReconciliationResult);
        var requestSyncFailures = 0;
        var planReconciliationFailures = 0;
        var requestsTimer = BeginStage("solicitudes Buk");
        IReadOnlyCollection<int> requestEmployeeIds = [];
        IReadOnlyCollection<int> reconciliationEmployeeIds = [];
        var requestUpsertStarted = false;
        try
        {
            // La relevancia se decide por RequestedAt (últimos N meses) más las excepciones
            // locales (pendientes, auditoría y goce futuro). No se usa end_after: el endpoint
            // filtra por fechas de goce, no por RequestedAt, y una solicitud reciente con goce
            // antiguo quedaría excluida. Tampoco start_before, que recortaría el goce futuro.
            var relevanceFrom = RequestRelevanceFrom(today);
            var requested = new List<BukVacationRequest>(
                await bukApiClient.GetRequestedVacationsAsync(connectionId, filter: null, cancellationToken));

            // El feed principal puede no incluir las aprobadas según el tenant/estado. Se consulta
            // siempre el estado approved para garantizar su recuperación; el upsert deduplica por
            // Id, así que una solicitud presente en ambos feeds se procesa una sola vez.
            requested.AddRange(await bukApiClient.GetRequestedVacationsAsync(
                connectionId,
                new BukVacationRequestFilter(Status: "approved"),
                cancellationToken));

            requestUpsertStarted = true;
            var upsert = await UpsertRequestsAsync(
                db,
                connectionId,
                requested,
                localIds,
                insertCutoff: null,
                today,
                relevanceFrom,
                verifyMissingAgainstBuk: true,
                cancellationToken);
            requests = upsert.Changed;
            requestEmployeeIds = upsert.EmployeeIds;
            // El feed global de solicitudes incluye empleados inactivos y pendientes. Se pueden
            // conservar sus solicitudes para auditoría, pero no disparar conciliación de planes
            // ni proyección contable fuera del conjunto elegible del sincronizador.
            reconciliationEmployeeIds = upsert.ReconciliationEmployeeIds
                .Where(eligibleEmployeeIds.Contains)
                .ToArray();
            EndStage(
                requestsTimer,
                $"cambiadas {upsert.Changed}; ausentes {upsert.Missing}; colaboradores {requestEmployeeIds.Count}.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            requestSyncFailures++;
            if (requestUpsertStarted)
                reconciliationEmployeeIds = localIds.Order().ToArray();
            EndStage(requestsTimer, $"error: {exception.Message}");
            logger.LogError(exception, "Error sincronizando solicitudes nuevas y sus planes.");
        }

        IReadOnlyCollection<int> postingEmployeeIds = [];
        if (bukPosting is not null && bukLedger?.Value.Enabled == true)
        {
            var postingTimer = BeginStage("posting Buk V2");
            postingEmployeeIds = await ProcessAllBukPostingAsync(cancellationToken);
            EndStage(
                postingTimer,
                $"colaboradores con posting/reserva {postingEmployeeIds.Count}.");
        }
        else
        {
            logger.LogInformation("Vacaciones: etapa «posting Buk V2» omitida (BukLedger deshabilitado).");
        }

        var projectionTargets = projectionIds
            .Concat(requestEmployeeIds)
            .Concat(postingEmployeeIds)
            .Where(eligibleEmployeeIds.Contains)
            .Where(employeeId => !emptyWithHistoryIds.Contains(employeeId))
            .Distinct()
            .ToList();
        if (projectionTargets.Count > 0)
        {
            var projectionTimer = BeginStage("proyección V2 a LedgerFinal");
            if (feedCoordinator is null)
            {
                var result = await VacationOfficialLedgerProjection.SynchronizeAsync(
                    db, projectionTargets, today, clock, cancellationToken);
                LogProjectionBlocks(result.BlockedEmployees);
                failed.AddRange(result.BlockedEmployees.Keys);
                projectionBlockedIds.UnionWith(result.BlockedEmployees.Keys);
            }
            else
            {
                // Reclamar en orden y por lotes acotados evita cruces de locks y no retiene una
                // conexión SQL por cada colaborador de una pasada completa.
                foreach (var batch in projectionTargets.Distinct().Order().Chunk(16))
                {
                    var projectionLeases = new List<IAsyncDisposable>(batch.Length);
                    try
                    {
                        foreach (var employeeId in batch)
                            projectionLeases.Add(await feedCoordinator.EnterAsync(employeeId, cancellationToken));
                        var result = await VacationOfficialLedgerProjection.SynchronizeAsync(
                            db, batch, today, clock, cancellationToken);
                        LogProjectionBlocks(result.BlockedEmployees);
                        failed.AddRange(result.BlockedEmployees.Keys);
                        projectionBlockedIds.UnionWith(result.BlockedEmployees.Keys);
                    }
                    finally
                    {
                        foreach (var lease in projectionLeases.AsEnumerable().Reverse())
                            await lease.DisposeAsync();
                    }
                }
            }
            EndStage(projectionTimer, $"colaboradores proyectados {projectionTargets.Count}.");
        }
        else
        {
            logger.LogInformation("Vacaciones: etapa «proyección V2 a LedgerFinal» omitida (sin cambios).");
        }

        // El desglose de planificación depende del Ledger V2 ya proyectado. Ejecutarlo antes
        // de la proyección deja asignaciones FIFO obsoletas hasta la siguiente sincronización.
        if (reconciliationEmployeeIds.Count > 0)
        {
            var reconciliationTimer = BeginStage("conciliación de planes");
            try
            {
                reconciliation = await VacationPlanReconciler.ReconcileAsync(
                    db, reconciliationEmployeeIds, clock, cancellationToken);
                EndStage(
                    reconciliationTimer,
                    $"creados {reconciliation.Created}; confirmados {reconciliation.Confirmed}; " +
                    $"eliminados {reconciliation.Deleted}; reabiertos {reconciliation.Reopened}.");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                planReconciliationFailures++;
                EndStage(reconciliationTimer, $"error: {exception.Message}");
                logger.LogError(exception, "Error conciliando planes de vacaciones.");
            }
        }
        else
        {
            logger.LogInformation("Vacaciones: etapa «conciliación de planes» omitida (sin solicitudes cambiadas).");
        }

        var balances = new BalanceSyncResult(0, 0, 0, 0);
        if (isFullPass)
        {
            var balancesTimer = BeginStage("saldos Buk");
            try
            {
                balances = await SyncBalancesAsync(
                    db,
                    connectionId,
                    targetIds
                        .Concat(omittedFutureHires.Select(item => item.EmployeeId))
                        .Distinct()
                        .ToList(),
                    cancellationToken);
                EndStage(
                    balancesTimer,
                    $"elegibles {balances.Processed + balances.Skipped + balances.OmittedFutureHire}; " +
                    $"procesados {balances.Processed}; actualizados {balances.Updated}; " +
                    $"omitidos {balances.Skipped}; fallidos {balances.Failed}; " +
                    $"omitidos por ingreso futuro {balances.OmittedFutureHire}.");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                EndStage(balancesTimer, $"error: {exception.Message}");
                logger.LogError(exception, "Error sincronizando saldos Buk de vacaciones.");
            }
        }
        else
        {
            logger.LogInformation("Vacaciones: etapa «saldos Buk» omitida (solo se ejecuta en el ciclo de las 03:00).");
        }

        // Un fallido por empleado queda aislado: se registra, se cuenta y la corrida sigue.
        failed = failed.Distinct().Order().ToList();
        var failedIds = failed.Count == 0
            ? null
            : string.Join(", ", failed.Take(100)) + (failed.Count > 100 ? $" . (+{failed.Count - 100} más)" : string.Empty);
        var omittedIds = omittedFutureHires.Count == 0
            ? null
            : string.Join(", ", omittedFutureHires.Take(100).Select(item => item.EmployeeId))
                + (omittedFutureHires.Count > 100 ? $" … (+{omittedFutureHires.Count - 100} más)" : string.Empty);

        var balancesFailedIds = balances.FailedIds is { Count: > 0 }
            ? string.Join(", ", balances.FailedIds)
            : null;

        syncWatch.Stop();
        logger.LogInformation(
            "Sincronización de vacaciones completada en {ElapsedMs} ms. Pasada: {Pass}. Objetivo: {Targets} activos. Omitidos por ingreso futuro: {Omitted}. Procesados: {Processed}. Fallidos técnicos: {Failed} [{FailedIds}]. Empleados con ambigüedad: {AmbiguousEmployees}; grupos preservados {AmbiguousGroupsPreserved}, nuevos {NewAmbiguousGroups}, modificados {ChangedAmbiguousGroups}. Feeds vacíos válidos: {EmptyValidFeeds}; vacíos con historial preservado: {EmptyFeedsWithHistory}. Grupos independientes actualizados: {IndependentGroupsUpdated}. Truncas ApiBuk: {Periods}. Solicitudes nuevas: {Requests}. C4 actualizados: {Ledger}. Planes: {Created} creados, {Adjusted} ajustados, {Confirmed} confirmados, {Deleted} eliminados, {Reopened} reabiertos. Saldos Buk: {BalancesProcessed} procesados, {BalancesUpdated} actualizados, {BalancesSkipped} omitidos, {BalancesFailed} fallidos [{BalancesFailedIds}], {BalancesOmitted} omitidos por ingreso futuro.",
            syncWatch.ElapsedMilliseconds, isFullPass ? "completa" : "incremental",
            targetIds.Count, omittedFutureHires.Count, processed, failed.Count, failedIds,
            ambiguousEmployeeIds.Count, employeeSync.AmbiguousGroupsPreserved,
            employeeSync.NewAmbiguousGroups, employeeSync.ChangedAmbiguousGroups,
            employeeSync.EmptyValidFeeds, emptyWithHistoryIds.Count, employeeSync.IndependentGroupsUpdated,
            periods, requests, ledgerUpdated,
            reconciliation.Created, reconciliation.Adjusted, reconciliation.Confirmed, reconciliation.Deleted, reconciliation.Reopened,
            balances.Processed, balances.Updated, balances.Skipped, balances.Failed, balancesFailedIds, balances.OmittedFutureHire);
        if (projectionTargets.Count > 0 || requests > 0 || ledgerUpdated > 0 || balances.Updated > 0)
            cacheRefreshSignal?.NotifyRefreshed();
        return new VacationSyncResult(
            periods, requests, 0, ledgerUpdated, failed.Count + requestSyncFailures + planReconciliationFailures, failedIds,
            balances.Processed, balances.Updated, balances.Skipped, balances.Failed,
            balances.OmittedFutureHire, balances.OmittedFutureHireIds,
            omittedFutureHires.Count, omittedIds, balancesFailedIds,
            ambiguousEmployeeIds.Count,
            ambiguousEmployeeIds.Count == 0 ? null : string.Join(", ", ambiguousEmployeeIds.Order()),
            employeeSync.NewAmbiguousGroups,
            employeeSync.ChangedAmbiguousGroups,
            employeeSync.IndependentGroupsUpdated,
            employeeSync.EmptyValidFeeds,
            emptyWithHistoryIds.Count,
            emptyWithHistoryIds.Count == 0 ? null : string.Join(", ", emptyWithHistoryIds.Order()),
            employeeSync.AmbiguousGroupsPreserved,
            requestSyncFailures,
            planReconciliationFailures,
            EmployeesProcessed: processed,
            EmployeesFailed: employeeSync.FailedIds.Count,
            EmployeeFailedIds: employeeSync.FailedIds.Count == 0 ? null : string.Join(", ", employeeSync.FailedIds.Order()),
            ProjectionBlocked: projectionBlockedIds.Count,
            ProjectionBlockedIds: projectionBlockedIds.Count == 0 ? null : string.Join(", ", projectionBlockedIds.Order()),
            OnboardingGenerated: employeeSync.OnboardingGenerated,
            OnboardingAlreadyIncorporated: employeeSync.OnboardingAlreadyIncorporated,
            OnboardingWithoutValidEvidence: employeeSync.OnboardingWithoutValidEvidence,
            OnboardingPeriodMismatch: employeeSync.OnboardingPeriodMismatch,
            OnboardingRequiresReview: employeeSync.OnboardingRequiresReview,
            OnboardingNormalized: employeeSync.OnboardingNormalized,
            OnboardingNormalizedIds: JoinIds(employeeSync.OnboardingNormalizedIds),
            OnboardingPeriodMismatchIds: JoinIds(employeeSync.OnboardingPeriodMismatchIds),
            OnboardingRequiresReviewIds: JoinIds(employeeSync.OnboardingRequiresReviewIds));
    }

    private async Task<EmployeeSyncOutcome> SyncEmployeesAsync(
        int connectionId,
        IReadOnlyList<int> targetIds,
        DateOnly today,
        IVacationMovementService closeService,
        bool fullPass,
        int? integrationRunId,
        CancellationToken cancellationToken)
    {
        if (targetIds.Count == 0)
        {
            logger.LogInformation("Vacaciones: etapa «earned_vacations y V2 por colaborador» omitida (sin objetivos).");
            return new EmployeeSyncOutcome(0, 0, 0, [], [], [], [], 0, 0, 0, 0, 0);
        }

        var periods = 0;
        var ledgerUpdated = 0;
        var processed = 0;
        var failed = new ConcurrentQueue<int>();
        var ambiguousEmployees = new ConcurrentDictionary<int, byte>();
        var emptyWithHistory = new ConcurrentDictionary<int, byte>();
        var emptyValid = 0;
        var ambiguousGroupsPreserved = 0;
        var newAmbiguousGroups = 0;
        var changedAmbiguousGroups = 0;
        var independentGroupsUpdated = 0;
        var onboardingGenerated = 0;
        var onboardingAlreadyIncorporated = 0;
        var onboardingWithoutValidEvidence = 0;
        var onboardingPeriodMismatch = 0;
        var onboardingRequiresReview = 0;
        var onboardingNormalized = 0;
        var onboardingNormalizedIds = new ConcurrentBag<int>();
        var onboardingPeriodMismatchIds = new ConcurrentBag<int>();
        var onboardingRequiresReviewIds = new ConcurrentBag<int>();
        var projectionIds = new ConcurrentDictionary<int, byte>();
        var concurrency = Math.Clamp(options.Value.MaxDegreeOfParallelism, 1, 16);
        var definitions = await LoadVacationDefinitionsAsync(cancellationToken);

        var timer = BeginStage("earned_vacations y V2 por colaborador");
        logger.LogInformation(
            "Vacaciones: refrescando {Count} colaboradores (concurrencia {Concurrency}).",
            targetIds.Count, concurrency);

        try
        {
            await Parallel.ForEachAsync(
                targetIds,
                new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = cancellationToken },
                async (employeeId, token) =>
                {
                    await using var worker = await dbContextFactory.CreateDbContextAsync(token);
                    await using var feedLease = feedCoordinator is null
                        ? null
                        : await feedCoordinator.EnterAsync(employeeId, token);

                    var earnedTask = CaptureAsync(
                        async () => (IReadOnlyList<BukEarnedVacation>?)await bukApiClient.GetEarnedVacationsAsync(connectionId, employeeId, token),
                        token);
                    var (earned, earnedError) = await earnedTask;

                    var stagedPeriods = new ApiPeriodSyncResult(0, 0, 0, 0);
                    var stagedLedger = false;
                    var ok = true;

                    if (earnedError is not null)
                    {
                        logger.LogError(earnedError,
                            "EmployeeID {EmployeeId}: error de lectura HTTP o validación de respuesta earned_vacations; se conserva evidencia y no se ejecutan motores contables. FailureStage={FailureStage}.",
                            employeeId, "HttpOrPayloadValidation");
                        if (consolidationState is not null)
                            await consolidationState.RecordQueryAsync(worker, employeeId, null,
                                VacationConsolidationEvidenceResult.QueryError, false, integrationRunId,
                                earnedError.Message, token);
                        ok = false;
                    }
                    else
                    {
                        try
                        {
                            // El incremental reduce los empleados consultados, no el feed del empleado.
                            // Persistimos toda respuesta earned_vacations para conservar evidencia C3.
                            stagedPeriods = await UpsertApiPeriodsAsync(
                                worker, employeeId, earned!, saveChanges: false, token, classifyOnly: true);
                            logger.LogInformation(
                                "EmployeeID {EmployeeId}: evidencia earned_vacations insertada {Inserted}, modificada {Updated}, sin cambios {Unchanged}, retirada por reconciliación {Deleted}.",
                                employeeId, stagedPeriods.Inserted, stagedPeriods.Updated,
                                stagedPeriods.Unchanged, stagedPeriods.Deleted);

                            if (stagedPeriods.EmptyWithoutHistory)
                            {
                                Interlocked.Increment(ref emptyValid);
                                Interlocked.Increment(ref onboardingWithoutValidEvidence);
                                await PersistFeedAndEvidenceAsync(worker, employeeId, earned!,
                                    VacationConsolidationEvidenceResult.Empty, true, integrationRunId, null, null, token);
                            }
                            else if (stagedPeriods.EmptyWithHistory)
                            {
                                emptyWithHistory.TryAdd(employeeId, 0);
                                Interlocked.Increment(ref onboardingRequiresReview);
                                onboardingRequiresReviewIds.Add(employeeId);
                                await PersistFeedAndEvidenceAsync(worker, employeeId, earned!,
                                    VacationConsolidationEvidenceResult.Empty, false, integrationRunId,
                                    "Feed vacío inesperado; se conserva la evidencia local y se omiten los motores contables.", null, token);
                            }
                            else if (stagedPeriods.AmbiguousGroups > 0)
                            {
                                ambiguousEmployees.TryAdd(employeeId, 0);
                                Interlocked.Increment(ref onboardingRequiresReview);
                                onboardingRequiresReviewIds.Add(employeeId);
                                Interlocked.Add(ref ambiguousGroupsPreserved, stagedPeriods.AmbiguousGroups);
                                Interlocked.Add(ref newAmbiguousGroups, stagedPeriods.NewAmbiguousGroups);
                                Interlocked.Add(ref changedAmbiguousGroups, stagedPeriods.ChangedAmbiguousGroups);
                                await PersistFeedAndEvidenceAsync(worker, employeeId, earned!,
                                    VacationConsolidationEvidenceResult.Ambiguous, true, integrationRunId,
                                    $"Se preservaron {stagedPeriods.AmbiguousGroups} grupos ambiguos; requiere revisión.", null, token);
                                if (!await HasAmbiguousCurrentTruncasAsync(worker, employeeId, earned!, today, token))
                                {
                                    var truncas = await VacationBukTruncasPosting.ApplyAsync(
                                        worker, movementService ?? new VacationMovementService(
                                            dbContextFactory, VacationSystemWriteGuard.Instance, clock),
                                        employeeId, earned!, today, token);
                                    LogTruncasResult(employeeId, truncas);
                                    if (truncas.Posted)
                                    {
                                        projectionIds.TryAdd(employeeId, 0);
                                        stagedLedger = true;
                                    }
                                }

                            }
                            else
                            {
                                await PersistFeedAndEvidenceAsync(worker, employeeId, earned!,
                                    VacationConsolidationEvidenceResult.CompleteValid, true, integrationRunId, null, null, token);

                                await ApplyAnnualDaysPolicyAsync(
                                    worker, employeeId, earned!, definitions, today, token);

                                var onboardingEvidence = earned!;
                                var onboarding = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                                    worker, closeService, employeeId, onboardingEvidence,
                                    today, clock.UtcStamp(), token);
                                LogOnboardingResult(employeeId, onboarding);
                                switch (onboarding.Outcome)
                                {
                                    case VacationEmployeeOnboardingOutcome.AperturaGenerada:
                                        Interlocked.Increment(ref onboardingGenerated);
                                        break;
                                    case VacationEmployeeOnboardingOutcome.YaIncorporado:
                                        Interlocked.Increment(ref onboardingAlreadyIncorporated);
                                        break;
                                    case VacationEmployeeOnboardingOutcome.SinEvidenciaValida:
                                        Interlocked.Increment(ref onboardingWithoutValidEvidence);
                                        break;
                                    case VacationEmployeeOnboardingOutcome.IncompatibilidadPeriodo:
                                        Interlocked.Increment(ref onboardingPeriodMismatch);
                                        onboardingPeriodMismatchIds.Add(employeeId);
                                        break;
                                    case VacationEmployeeOnboardingOutcome.RequiereRevision:
                                        Interlocked.Increment(ref onboardingRequiresReview);
                                        onboardingRequiresReviewIds.Add(employeeId);
                                        break;
                                }
                                if (!string.IsNullOrWhiteSpace(onboarding.NormalizationDetail))
                                {
                                    Interlocked.Increment(ref onboardingNormalized);
                                    onboardingNormalizedIds.Add(employeeId);
                                }

                                var close = await VacationPeriodCloseV2.ApplyAsync(
                                    worker, closeService, employeeId, today, clock.UtcStamp(), token);
                                if (consolidationState is not null)
                                    await consolidationState.MarkClosedPeriodsAsync(
                                        worker, employeeId, close.ClosedPeriods, today, token);
                                LogCloseResult(employeeId, close);
                                earned = ExcludeClosedProportional(onboardingEvidence, close.ClosedPeriods);
                                var v2Changed = onboarding.Onboarded || close.Closed > 0;

                                if (!onboarding.Onboarded && onboarding.Kind == "Ingreso futuro")
                                {
                                    earned = [];
                                }
                                else
                                {
                                    var truncas = await VacationBukTruncasPosting.ApplyAsync(
                                        worker, closeService, employeeId, onboardingEvidence,
                                        today, token);
                                    LogTruncasResult(employeeId, truncas);
                                    v2Changed |= truncas.Posted;
                                }

                                if (v2Changed)
                                {
                                    projectionIds.TryAdd(employeeId, 0);
                                    stagedLedger = true;
                                }
                            }
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            if (consolidationState is not null && earned is not null)
                            {
                                try
                                {
                                    await PersistFeedAndEvidenceAsync(worker, employeeId, earned,
                                        VacationConsolidationEvidenceResult.Incomplete, false, integrationRunId,
                                        exception.Message, null, token);
                                }
                                catch (Exception auditException)
                                {
                                    logger.LogError(auditException, "EmployeeID {EmployeeId}: no se pudo registrar el resultado de evidencia vacacional.", employeeId);
                                }
                            }
                            logger.LogError(exception, "EmployeeID {EmployeeId}: error preparando el Ledger V2.", employeeId);
                            ok = false;
                        }
                    }

                    try
                    {
                        await worker.SaveChangesAsync(token);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        logger.LogError(exception,
                            "EmployeeID {EmployeeId}: fallo de persistencia earned_vacations/V2; el lote del empleado no se contabiliza como aplicado. FailureStage={FailureStage}.",
                            employeeId, "Persistence");
                        ok = false;
                    }

                    if (ok)
                    {
                        if (stagedLedger) Interlocked.Increment(ref ledgerUpdated);
                        Interlocked.Add(ref periods, stagedPeriods.Inserted + stagedPeriods.Updated);
                        if (ambiguousEmployees.ContainsKey(employeeId))
                            Interlocked.Add(ref independentGroupsUpdated, stagedPeriods.Inserted + stagedPeriods.Updated);
                    }
                    if (!ok) failed.Enqueue(employeeId);
                    var done = Interlocked.Increment(ref processed);
                    if (done % 50 == 0)
                    {
                        logger.LogInformation(
                            "Vacaciones: {Processed}/{Total} empleados procesados (periodos: {Periods}, fallidos: {Failed}).",
                            done, targetIds.Count, Volatile.Read(ref periods), failed.Count);
                    }
                });
        }
        catch (OperationCanceledException)
        {
            EndStage(timer, $"cancelada; procesados {processed}; fallidos {failed.Count}; truncas {periods}; ledger {ledgerUpdated}.");
            throw;
        }

        EndStage(timer, $"procesados {processed}; fallidos {failed.Count}; truncas {periods}; ledger actualizado {ledgerUpdated}.");
        return new EmployeeSyncOutcome(
            periods, processed, ledgerUpdated, failed.ToArray(), projectionIds.Keys.ToArray(),
            ambiguousEmployees.Keys.ToArray(), emptyWithHistory.Keys.ToArray(),
            newAmbiguousGroups, changedAmbiguousGroups, independentGroupsUpdated, emptyValid,
            ambiguousGroupsPreserved,
            onboardingGenerated, onboardingAlreadyIncorporated, onboardingWithoutValidEvidence,
            onboardingPeriodMismatch, onboardingRequiresReview, onboardingNormalized,
            onboardingNormalizedIds.ToArray(), onboardingPeriodMismatchIds.ToArray(),
            onboardingRequiresReviewIds.ToArray());
    }

    private StageTimer BeginStage(string name)
    {
        logger.LogInformation("Vacaciones: etapa «{Stage}» iniciada.", name);
        return new StageTimer(name, Stopwatch.StartNew());
    }

    private void EndStage(StageTimer stage, string result)
    {
        stage.Watch.Stop();
        logger.LogInformation(
            "Vacaciones: etapa «{Stage}» finalizada en {ElapsedMs} ms. {Result}",
            stage.Name, stage.Watch.ElapsedMilliseconds, result);
    }

    private sealed record StageTimer(string Name, Stopwatch Watch);

    private sealed record EmployeeSyncOutcome(
        int Periods,
        int Processed,
        int LedgerUpdated,
        IReadOnlyCollection<int> FailedIds,
        IReadOnlyCollection<int> ProjectionIds,
        IReadOnlyCollection<int> AmbiguousEmployeeIds,
        IReadOnlyCollection<int> EmptyWithHistoryIds,
        int NewAmbiguousGroups,
        int ChangedAmbiguousGroups,
        int IndependentGroupsUpdated,
        int EmptyValidFeeds,
        int AmbiguousGroupsPreserved,
        int OnboardingGenerated = 0,
        int OnboardingAlreadyIncorporated = 0,
        int OnboardingWithoutValidEvidence = 0,
        int OnboardingPeriodMismatch = 0,
        int OnboardingRequiresReview = 0,
        int OnboardingNormalized = 0,
        IReadOnlyCollection<int>? OnboardingNormalizedIds = null,
        IReadOnlyCollection<int>? OnboardingPeriodMismatchIds = null,
        IReadOnlyCollection<int>? OnboardingRequiresReviewIds = null);

    private async Task<ActiveEmployeesEligibility> LoadLocalEligibilityAsync(
        IbrDbContext db,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var candidates = await db.Employees
            .AsNoTracking()
            .Where(employee => employee.CompanyId == options.Value.CompanyId
                               && employee.Status == "activo")
            .Select(employee => new { employee.EmployeeId, employee.HireDate })
            .ToListAsync(cancellationToken);

        var eligible = new List<int>(candidates.Count);
        var omitted = new List<FutureHire>();
        foreach (var candidate in candidates)
        {
            if (candidate.HireDate is { } hireDate && hireDate > today)
            {
                omitted.Add(new FutureHire(candidate.EmployeeId, hireDate));
            }
            else
            {
                eligible.Add(candidate.EmployeeId);
            }
        }

        return new ActiveEmployeesEligibility(eligible, omitted);
    }

    private async Task<IReadOnlyList<int>> FindNewVinculoTargetsAsync(
        IbrDbContext db,
        IReadOnlyList<int> eligible,
        CancellationToken cancellationToken)
    {
        if (eligible.Count == 0) return [];

        var ids = eligible.ToArray();
        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.EmployeeId))
            .Select(employee => new { employee.EmployeeId, employee.HireDate })
            .ToListAsync(cancellationToken);

        var existingLinks = (await db.VacationMovements
                .AsNoTracking()
                .Where(movement => ids.Contains(movement.EmployeeId)
                                   && movement.State == VacationMovementState.Vigente
                                   && movement.VinculoLaboralId != null)
                .Select(movement => new { movement.EmployeeId, movement.VinculoLaboralId })
                .ToListAsync(cancellationToken))
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(row => row.VinculoLaboralId!.Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase));

        var targets = new List<int>();
        foreach (var employee in employees)
        {
            if (employee.HireDate is not { } hireDate) continue;
            var vinculo = CesesClaves.VinculoLaboralId(employee.EmployeeId, hireDate);
            if (!existingLinks.TryGetValue(employee.EmployeeId, out var links)
                || !links.Contains(vinculo))
            {
                targets.Add(employee.EmployeeId);
            }
        }

        return targets;
    }

    /// <summary>
    /// En la pasada incremental solo se consulta Buk para los vínculos nuevos. Esta segunda señal
    /// agrega dos casos que también pueden cambiar la política nominal sin un vínculo nuevo:
    /// una política local aún no confirmada, o el vencimiento del último período conocido
    /// (aniversario), momento en que Buk puede publicar un nuevo devengo con otra definición.
    /// </summary>
    private async Task<IReadOnlyList<int>> FindPolicyRefreshTargetsAsync(
        IbrDbContext db,
        IReadOnlyList<int> eligible,
        DateOnly today,
        IReadOnlyList<int> newVinculoTargets,
        CancellationToken cancellationToken)
    {
        if (eligible.Count == 0) return newVinculoTargets;

        int[] ids = eligible.ToArray();
        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.EmployeeId))
            .Select(employee => new { employee.EmployeeId, employee.HireDate, employee.DiasVacacionesAnuales })
            .ToListAsync(cancellationToken);
        var evidence = await db.PeriodosApiBuk
            .AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId))
            .ToListAsync(cancellationToken);
        var definitions = await db.VacationDefinitions
            .AsNoTracking()
            .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);
        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => ids.Contains(period.EmployeeId))
            .ToListAsync(cancellationToken);
        var evidenceByEmployee = evidence.ToLookup(row => row.EmployeeId);
        var periodsByEmployee = employeePeriods.ToLookup(period => period.EmployeeId);
        var targets = new HashSet<int>(newVinculoTargets);

        foreach (var employee in employees)
        {
            var rows = evidenceByEmployee[employee.EmployeeId].ToList();
            if (rows.Count == 0) continue;

            DateOnly? vinculoStart = VacationPeriodResolver.ResolveAnchor(
                employee.HireDate, periodsByEmployee[employee.EmployeeId]);
            var resolution = VacationPolicyResolver.ResolveCurrent(
                rows, definitions, today, vinculoStart, employee.DiasVacacionesAnuales);
            if (!resolution.IsConfirmed)
            {
                targets.Add(employee.EmployeeId);
                continue;
            }

            var latestStart = rows
                .Where(VacationPolicyResolver.HasPolicyEvidence)
                .Select(row => row.PeriodStartDate)
                .DefaultIfEmpty()
                .Max();
            if (latestStart != default && latestStart.AddYears(1) <= today)
            {
                targets.Add(employee.EmployeeId);
                continue;
            }

            if (HasCurrentProportionalTruncasEvidence(
                    employee.HireDate,
                    rows,
                    periodsByEmployee[employee.EmployeeId].ToList(),
                    today))
            {
                targets.Add(employee.EmployeeId);
            }
        }

        return targets.OrderBy(id => id).ToList();
    }

    private static bool HasCurrentProportionalTruncasEvidence(
        DateOnly? hireDate,
        IReadOnlyList<VacationApiBuk> evidence,
        IReadOnlyList<EmployeePeriod> employeePeriods,
        DateOnly today)
    {
        if (hireDate is not { } hiredOn || hiredOn > today) return false;
        var anchor = VacationPeriodResolver.ResolveAnchor(hiredOn, employeePeriods);
        if (anchor is null) return false;
        var current = VacationPeriodResolver.Generate(anchor.Value, today, extraFuture: 0).LastOrDefault();
        if (current is null) return false;

        var proportional = evidence.Where(row => row.IsProportional
                && row.PeriodStartDate >= hiredOn
                && row.PeriodStartDate <= today
                && string.Equals($"{row.PeriodStartDate.Year}-{row.PeriodStartDate.Year + 1}",
                    current.Label, StringComparison.OrdinalIgnoreCase))
            .ToList();
        // Una discrepancia contra el Ledger local solo detecta evidencia ya observada. Buk puede
        // modificar earned_days sin señal local; por eso cada incremental vuelve a consultar a
        // colaboradores con trunca proporcional del período vigente. ApplyAsync compara el feed
        // nuevo con los movimientos y solo publica un delta real.
        return proportional.Count > 0;
    }

    private sealed record FutureHire(int EmployeeId, DateOnly HireDate);

    private sealed record ActiveEmployeesEligibility(
        IReadOnlyList<int> Eligible,
        IReadOnlyList<FutureHire> OmittedFutureHires);

    public Task<VacationSyncResult> SyncEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken = default) =>
        SyncEmployeeCoreAsync(connectionId, employeeId, integrationRunId: null, cancellationToken);

    public Task<VacationSyncResult> SyncEmployeeWithRunAsync(
        int connectionId, int employeeId, int? integrationRunId, CancellationToken cancellationToken = default) =>
        SyncEmployeeCoreAsync(connectionId, employeeId, integrationRunId, cancellationToken);

    private async Task<VacationSyncResult> SyncEmployeeCoreAsync(
        int connectionId, int employeeId, int? integrationRunId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var feedLease = feedCoordinator is null
            ? null
            : await feedCoordinator.EnterAsync(employeeId, cancellationToken);
        var employee = await db.Employees.FirstOrDefaultAsync(candidate => candidate.EmployeeId == employeeId, cancellationToken)
            ?? throw new InvalidOperationException($"No existe el colaborador #{employeeId}; no es un Id de Buk conocido por esta conexión.");

        // Escaneo manual (Remuneraciones): SE TRAE TODO EL HISTÓRICO de earned_vacations sin la
        // optimización del cron; es el camino para conciliar de fondo un caso con discrepancias.
        // Las dos lecturas de Buk son independientes: salen en paralelo y todo se guarda UNA vez.
        var earnedTask = bukApiClient.GetEarnedVacationsAsync(connectionId, employeeId, cancellationToken);
        var availableTask = bukApiClient.GetAvailableVacationsAsync(connectionId, employeeId, cancellationToken);
        try
        {
            await Task.WhenAll(earnedTask, availableTask);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (consolidationState is not null)
            {
                var queryResult = earnedTask.IsCompletedSuccessfully
                    ? earnedTask.Result.Count == 0 ? VacationConsolidationEvidenceResult.Empty : VacationConsolidationEvidenceResult.CompleteValid
                    : VacationConsolidationEvidenceResult.QueryError;
                await consolidationState.RecordQueryAsync(db, employeeId,
                    earnedTask.IsCompletedSuccessfully ? earnedTask.Result : null,
                    queryResult, earnedTask.IsCompletedSuccessfully, integrationRunId,
                    earnedTask.Exception?.GetBaseException().Message ?? exception.Message, cancellationToken);
            }
            throw;
        }
        var earned = earnedTask.Result;
        var today = clock.PeruToday();
        var closeService = movementService ?? new VacationMovementService(
            dbContextFactory, VacationSystemWriteGuard.Instance, clock);

        ApiPeriodSyncResult apiPeriods;
        try
        {
            apiPeriods = await UpsertApiPeriodsAsync(db, employeeId, earned, saveChanges: false, cancellationToken, classifyOnly: true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (consolidationState is not null)
            {
                var ambiguous = exception.Message.Contains("identidad ambigua", StringComparison.OrdinalIgnoreCase);
                await consolidationState.RecordQueryAsync(db, employeeId, earned,
                    ambiguous ? VacationConsolidationEvidenceResult.Ambiguous : VacationConsolidationEvidenceResult.Incomplete,
                    ambiguous, integrationRunId, exception.Message, cancellationToken);
            }
            throw;
        }
        if (apiPeriods.AmbiguousGroups > 0 || apiPeriods.EmptyWithHistory || apiPeriods.EmptyWithoutHistory)
        {
            var queryResult = apiPeriods.AmbiguousGroups > 0
                    ? VacationConsolidationEvidenceResult.Ambiguous
                    : VacationConsolidationEvidenceResult.Empty;
                await PersistFeedAndEvidenceAsync(
                    db, employeeId, earned, queryResult,
                    isComplete: !apiPeriods.EmptyWithHistory,
                    integrationRunId,
                    apiPeriods.EmptyWithHistory
                        ? "Feed vacío inesperado; se conserva la evidencia local."
                        : apiPeriods.AmbiguousGroups > 0
                            ? $"Se preservaron {apiPeriods.AmbiguousGroups} grupos ambiguos; requiere revisión."
                            : null,
                    trackingIds: null,
                    cancellationToken);

            // La lectura de saldo se lanzó en paralelo; se espera para no dejar trabajo activo,
            // pero no se proyecta ni se publica evidencia contable a partir del feed parcial.
            var partialBalanceApplied = false;
            try
            {
                var partialAvailable = await availableTask;
                if (TryMapBalances(employeeId, partialAvailable,
                        out var partialSaldoActual, out var partialSaldoLegales, out var partialSaldoVencidas))
                {
                    employee.SaldoActualBuk = partialSaldoActual;
                    employee.SaldoLegalesBuk = partialSaldoLegales;
                    employee.SaldoLegalesVencidasBuk = partialSaldoVencidas;
                    employee.SaldosBukSyncAt = clock.UtcStamp();
                    partialBalanceApplied = true;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "EmployeeID {EmployeeId}: no se aplicó saldo tras una respuesta earned_vacations incompleta o ambigua.", employeeId);
            }
            await db.SaveChangesAsync(cancellationToken);

            var isAmbiguous = apiPeriods.AmbiguousGroups > 0;
            var partialLedgerUpdated = false;
            if (isAmbiguous && !apiPeriods.EmptyWithHistory && !apiPeriods.EmptyWithoutHistory
                && !await HasAmbiguousCurrentTruncasAsync(db, employeeId, earned, today, cancellationToken))
            {
                var truncas = await VacationBukTruncasPosting.ApplyAsync(
                    db, closeService, employeeId, earned, today, cancellationToken);
                LogTruncasResult(employeeId, truncas);
                partialLedgerUpdated = truncas.Posted;
                if (partialLedgerUpdated)
                {
                    await db.SaveChangesAsync(cancellationToken);
                    await VacationOfficialLedgerProjection.SynchronizeAsync(
                        db, [employeeId], today, clock, cancellationToken, throwOnBlocked: true);
                }
            }
            logger.LogWarning(
                "EmployeeID {EmployeeId}: sincronización parcial segura; grupos independientes {Updated}, ambiguos {Ambiguous}, nuevos {New}, modificados {Changed}, feed vacío con historial {EmptyWithHistory}.",
                employeeId, apiPeriods.Inserted + apiPeriods.Updated, apiPeriods.AmbiguousGroups,
                apiPeriods.NewAmbiguousGroups, apiPeriods.ChangedAmbiguousGroups, apiPeriods.EmptyWithHistory);
            return new VacationSyncResult(
                apiPeriods.Inserted + apiPeriods.Updated, 0,
                AmbiguousEmployees: isAmbiguous ? 1 : 0,
                AmbiguousEmployeeIds: isAmbiguous ? employeeId.ToString() : null,
                NewAmbiguousGroups: apiPeriods.NewAmbiguousGroups,
                ChangedAmbiguousGroups: apiPeriods.ChangedAmbiguousGroups,
                AmbiguousGroupsPreserved: apiPeriods.AmbiguousGroups,
                LedgerUpdated: partialLedgerUpdated ? 1 : 0,
                IndependentGroupsUpdated: apiPeriods.Inserted + apiPeriods.Updated,
                EmptyValidFeeds: apiPeriods.EmptyWithoutHistory ? 1 : 0,
                EmptyFeedsWithHistory: apiPeriods.EmptyWithHistory ? 1 : 0,
                EmptyFeedsWithHistoryIds: apiPeriods.EmptyWithHistory ? employeeId.ToString() : null,
                BalancesProcessed: 1,
                BalancesUpdated: partialBalanceApplied ? 1 : 0,
                BalancesFailed: partialBalanceApplied ? 0 : 1,
                BalancesFailedIds: partialBalanceApplied ? null : employeeId.ToString(),
                EmployeesProcessed: 1,
                OnboardingWithoutValidEvidence: !isAmbiguous && apiPeriods.EmptyWithoutHistory ? 1 : 0,
                OnboardingRequiresReview: isAmbiguous || apiPeriods.EmptyWithHistory ? 1 : 0,
                OnboardingRequiresReviewIds: isAmbiguous || apiPeriods.EmptyWithHistory ? employeeId.ToString() : null,
                OnboardingOutcome: isAmbiguous || apiPeriods.EmptyWithHistory
                    ? VacationEmployeeOnboardingOutcome.RequiereRevision
                    : VacationEmployeeOnboardingOutcome.SinEvidenciaValida,
                OnboardingDetail: isAmbiguous
                    ? "Feed earned_vacations ambiguo; onboarding omitido."
                    : apiPeriods.EmptyWithHistory
                        ? "Feed earned_vacations vacío con historial local; onboarding omitido."
                        : "Feed earned_vacations vacío válido sin historial; sin evidencia para apertura.");
        }
        await PersistFeedAndEvidenceAsync(db, employeeId, earned,
            earned.Count == 0 ? VacationConsolidationEvidenceResult.Empty : VacationConsolidationEvidenceResult.CompleteValid,
            true, integrationRunId, null, trackingIds: null, cancellationToken);
        var periods = apiPeriods.Inserted + apiPeriods.Updated;
        logger.LogInformation(
            "EmployeeID {EmployeeId}: evidencia earned_vacations insertada {Inserted}, modificada {Updated}, sin cambios {Unchanged}, retirada por reconciliación {Deleted}.",
            employeeId, apiPeriods.Inserted, apiPeriods.Updated, apiPeriods.Unchanged, apiPeriods.Deleted);

        var definitions = await LoadVacationDefinitionsAsync(cancellationToken);
        await ApplyAnnualDaysPolicyAsync(db, employeeId, earned, definitions, today, cancellationToken);

        var onboardingEvidence = earned;
        var onboarding = await VacationEmployeeLedgerOnboarding.ApplyAsync(
            db, closeService, employeeId, onboardingEvidence,
            today, clock.UtcStamp(), cancellationToken);
        LogOnboardingResult(employeeId, onboarding);

        var close = await VacationPeriodCloseV2.ApplyAsync(
            db, closeService, employeeId, today, clock.UtcStamp(), cancellationToken);
        if (consolidationState is not null)
            await consolidationState.MarkClosedPeriodsAsync(db, employeeId, close.ClosedPeriods, today, cancellationToken);
        LogCloseResult(employeeId, close);
        earned = ExcludeClosedProportional(onboardingEvidence, close.ClosedPeriods);

        var ledgerChanged = onboarding.Onboarded || close.Closed > 0;
        if (!onboarding.Onboarded && onboarding.Kind == "Ingreso futuro")
        {
            earned = [];
        }
        else
        {
            var truncas = await VacationBukTruncasPosting.ApplyAsync(
                db, closeService, employeeId, onboardingEvidence, today, cancellationToken);
            LogTruncasResult(employeeId, truncas);
            ledgerChanged |= truncas.Posted;
        }

        var ledgerUpdated = ledgerChanged ? 1 : 0;

        var available = await availableTask;
        var balanceApplied = TryMapBalances(employeeId, available, out var saldoActual, out var saldoLegales, out var saldoVencidas);
        if (balanceApplied)
        {
            employee.SaldoActualBuk = saldoActual;
            employee.SaldoLegalesBuk = saldoLegales;
            employee.SaldoLegalesVencidasBuk = saldoVencidas;
            employee.SaldosBukSyncAt = clock.UtcStamp();
        }
        else
        {
            logger.LogWarning(
                "EmployeeID {EmployeeId}: vacations_available inválido; se conserva el saldo previo.",
                employeeId);
        }
        await db.SaveChangesAsync(cancellationToken);

        var requested = await bukApiClient.GetRequestedVacationsAsync(connectionId, filter: null, cancellationToken);
        var upsert = await UpsertRequestsAsync(
            db,
            connectionId,
            requested,
            new HashSet<int> { employeeId },
            insertCutoff: null,
            today: clock.PeruToday(),
            relevanceFrom: null,
            verifyMissingAgainstBuk: true,
            cancellationToken);

        // El escaneo manual también deja los planes alineados con Buk en el mismo instante.
        var reconciliation = await VacationPlanReconciler.ReconcileAsync(db, [employeeId], clock, cancellationToken);
        await ProcessBukPostingAsync([employeeId], cancellationToken);
        var projectionResult = await VacationOfficialLedgerProjection.SynchronizeAsync(
            db, [employeeId], today, clock, cancellationToken);
        LogProjectionBlocks(projectionResult.BlockedEmployees);

        logger.LogInformation(
            "Sincronización del colaborador {EmployeeId}: periodos ApiBuk {Periods}, saldo {Saldo}, solicitudes {Requests}, C4 {Ledger}, planes ajustados {Reconciled}.",
            employeeId, periods, employee.SaldoActualBuk, upsert.Changed, ledgerUpdated, reconciliation.Total);
        return new VacationSyncResult(
            periods,
            upsert.Changed,
            upsert.Missing,
            ledgerUpdated,
            BalancesProcessed: 1,
            BalancesUpdated: balanceApplied ? 1 : 0,
            BalancesSkipped: 0,
            BalancesFailed: balanceApplied ? 0 : 1,
            BalancesFailedIds: balanceApplied ? null : employeeId.ToString(),
            EmployeesProcessed: 1,
            OnboardingGenerated: onboarding.Outcome == VacationEmployeeOnboardingOutcome.AperturaGenerada ? 1 : 0,
            OnboardingAlreadyIncorporated: onboarding.Outcome == VacationEmployeeOnboardingOutcome.YaIncorporado ? 1 : 0,
            OnboardingWithoutValidEvidence: onboarding.Outcome == VacationEmployeeOnboardingOutcome.SinEvidenciaValida ? 1 : 0,
            OnboardingPeriodMismatch: onboarding.Outcome == VacationEmployeeOnboardingOutcome.IncompatibilidadPeriodo ? 1 : 0,
            OnboardingRequiresReview: onboarding.Outcome == VacationEmployeeOnboardingOutcome.RequiereRevision ? 1 : 0,
            OnboardingNormalized: string.IsNullOrWhiteSpace(onboarding.NormalizationDetail) ? 0 : 1,
            OnboardingNormalizedIds: string.IsNullOrWhiteSpace(onboarding.NormalizationDetail) ? null : employeeId.ToString(),
            OnboardingPeriodMismatchIds: onboarding.Outcome == VacationEmployeeOnboardingOutcome.IncompatibilidadPeriodo ? employeeId.ToString() : null,
            OnboardingRequiresReviewIds: onboarding.Outcome == VacationEmployeeOnboardingOutcome.RequiereRevision ? employeeId.ToString() : null,
            OnboardingOutcome: onboarding.Outcome,
            OnboardingDetail: onboarding.NormalizationDetail ?? onboarding.Reason);
    }

    /// <summary>
    /// Refresca <c>vacations_available</c> en <c>Empleados</c>. La pasada de la mañana (antes de las
    /// 12:00 de Lima, donde corre el cron de las 03:00) sincroniza toda la nómina elegible aunque
    /// un escaneo manual haya dejado marcas frescas. Las pasadas de 12:00/17:00 solo procesan
    /// empleados con solicitudes modificadas o con <c>SaldosBukSyncAt</c> pendiente (nulo o anterior
    /// al inicio del día en Lima). Una respuesta vacía no se interpreta como cero: se conserva el
    /// saldo previo y queda pendiente. La decisión se toma con la hora y la BD, no con memoria del
    /// proceso, por lo que un reinicio conserva el comportamiento.
    /// </summary>
    private async Task<BalanceSyncResult> SyncBalancesAsync(
        IbrDbContext db,
        int connectionId,
        IReadOnlyCollection<int> targetIds,
        CancellationToken cancellationToken)
    {
        if (targetIds.Count == 0) return new BalanceSyncResult(0, 0, 0, 0);

        var targets = targetIds.ToHashSet();
        var today = clock.PeruToday();
        var states = await db.Employees
            .AsNoTracking()
            .Where(employee => targets.Contains(employee.EmployeeId))
            .Select(employee => new { employee.EmployeeId, employee.HireDate })
            .ToListAsync(cancellationToken);

        var futureHireIds = states
            .Where(state => state.HireDate is { } hireDate && hireDate > today)
            .Select(state => state.EmployeeId)
            .ToHashSet();
        var balanceTargets = targets
            .Where(employeeId => !futureHireIds.Contains(employeeId))
            .ToHashSet();

        var processed = 0;
        var updated = 0;
        var failed = 0;
        var failedIds = new ConcurrentBag<int>();

        if (balanceTargets.Count > 0)
        {
            var concurrency = Math.Clamp(options.Value.MaxDegreeOfParallelism, 1, 16);
            await Parallel.ForEachAsync(
                balanceTargets,
                new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = cancellationToken },
                async (employeeId, token) =>
                {
                    Interlocked.Increment(ref processed);
                    try
                    {
                        await using var worker = await dbContextFactory.CreateDbContextAsync(token);
                        var employee = await worker.Employees.FirstOrDefaultAsync(
                            candidate => candidate.EmployeeId == employeeId, token);
                        if (employee is null)
                        {
                            Interlocked.Increment(ref failed);
                            failedIds.Add(employeeId);
                            return;
                        }

                        var available = await bukApiClient.GetAvailableVacationsAsync(connectionId, employeeId, token);
                        if (!TryMapBalances(employeeId, available, out var saldoActual, out var saldoLegales, out var saldoVencidas))
                        {
                            logger.LogWarning(
                                "EmployeeID {EmployeeId}: vacations_available inválido; se conserva el saldo previo.",
                                employeeId);
                            Interlocked.Increment(ref failed);
                            failedIds.Add(employeeId);
                            return;
                        }

                        employee.SaldoActualBuk = saldoActual;
                        employee.SaldoLegalesBuk = saldoLegales;
                        employee.SaldoLegalesVencidasBuk = saldoVencidas;
                        employee.SaldosBukSyncAt = clock.UtcStamp();
                        await worker.SaveChangesAsync(token);
                        Interlocked.Increment(ref updated);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        logger.LogError(
                            exception,
                            "EmployeeID {EmployeeId}: error sincronizando saldos Buk (vacations_available).",
                            employeeId);
                        Interlocked.Increment(ref failed);
                        failedIds.Add(employeeId);
                    }
                });
        }

        var omittedIds = futureHireIds.Count == 0
            ? null
            : string.Join(", ", futureHireIds.Take(100))
                + (futureHireIds.Count > 100 ? $" … (+{futureHireIds.Count - 100} más)" : string.Empty);

        logger.LogInformation(
            "Saldos Buk: nómina elegible {Eligible}, procesados {Processed}, actualizados {Updated}, omitidos por ingreso futuro {OmittedFuture}, fallidos {Failed}.",
            balanceTargets.Count, processed, updated, futureHireIds.Count, failed);

        return new BalanceSyncResult(
            processed, updated, 0, failed, futureHireIds.Count, omittedIds,
            failedIds.OrderBy(id => id).ToArray());
    }

    /// <summary>
    /// Actualiza el derecho anual nominal desde la política resuelta con evidencia Buk. Solo aplica
    /// políticas confirmadas: las pendientes, desconocidas o ambiguas se registran para revisión y
    /// dejan intacto el valor previo (nunca se cae silenciosamente a 30 días).
    /// </summary>
    private async Task ApplyAnnualDaysPolicyAsync(
        IbrDbContext db,
        int employeeId,
        IReadOnlyList<BukEarnedVacation> source,
        IReadOnlyDictionary<int, VacationDefinition> definitions,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var evidence = new List<VacationApiBuk>(source.Count);
        foreach (var item in source)
        {
            if (ParseDate(item.PeriodStartDate) is not { } start) continue;

            evidence.Add(new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = item.VacationDefinitionId,
                PeriodStartDate = start,
                EarnedDays = item.EarnedDays,
                IsProportional = item.Proportional ?? false,
                Compensated = item.Compensated ?? false,
            });
        }

        if (evidence.Count == 0) return;

        var employee = await db.Employees
            .FirstOrDefaultAsync(candidate => candidate.EmployeeId == employeeId, cancellationToken);
        if (employee is null) return;

        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => period.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);
        var vinculoStart = VacationPeriodResolver.ResolveAnchor(employee.HireDate, employeePeriods);

        var resolution = VacationPolicyResolver.ResolveCurrent(
            evidence, definitions, today, vinculoStart, employee.DiasVacacionesAnuales);
        if (resolution.IsConfirmed && resolution.NominalAnnualDays is { } nominal)
        {
            if (employee.DiasVacacionesAnuales != nominal)
            {
                employee.DiasVacacionesAnuales = nominal;
                logger.LogInformation(
                    "EmployeeID {EmployeeId}: derecho anual nominal {Days} días desde política {Code} (Def-{DefinitionId}).",
                    employeeId, nominal, resolution.Code ?? "(sin código)", resolution.DefinitionId);
            }

            return;
        }

        // Un valor previo no confirmado no debe quedar como si fuera una política válida.
        if (resolution.InheritedAnnualDays is not null)
        {
            employee.DiasVacacionesAnuales = null;
        }

        logger.LogWarning(
            "EmployeeID {EmployeeId}: política vacacional no confirmada ({Status}): {Reason}. Derecho anual heredado {Inherited}.",
            employeeId, resolution.Status, resolution.ReviewReason,
            resolution.InheritedAnnualDays?.ToString("0.##") ?? "(sin valor)");
    }

    private async Task<IReadOnlyDictionary<int, VacationDefinition>> LoadVacationDefinitionsAsync(
        CancellationToken cancellationToken)
    {
        await using var definitionsDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await definitionsDb.VacationDefinitions
            .AsNoTracking()
            .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);
    }

    /// <summary>
    /// Espejo completo de <c>earned_vacations</c> en <c>Vacaciones_ApiBuk</c> (Capa 3).
    /// El llamador limita los empleados; toda respuesta completa del empleado se reconcilia.
    /// Con <paramref name="saveChanges"/> en falso deja los cambios staging: quien orquesta guarda
    /// una sola vez por empleado.
    /// La conciliación con C1 y la generación del ledger C4 se hacen en fases posteriores sobre esta
    /// capa cruda, sin heurísticas de gemelos.
    /// </summary>
    private static async Task<bool> HasAmbiguousCurrentTruncasAsync(
        IbrDbContext db, int employeeId, IReadOnlyList<BukEarnedVacation> feed,
        DateOnly today, CancellationToken cancellationToken)
    {
        var employee = await db.Employees.AsNoTracking()
            .FirstOrDefaultAsync(row => row.EmployeeId == employeeId, cancellationToken);
        if (employee?.HireDate is not { } hireDate) return false;
        var periods = await db.EmployeePeriods.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId).ToListAsync(cancellationToken);
        var anchor = VacationPeriodResolver.ResolveAnchor(hireDate, periods);
        if (anchor is null) return false;
        var current = VacationPeriodResolver.Generate(anchor.Value, today, extraFuture: 0).LastOrDefault();
        if (current is null) return false;
        var matching = feed.Where(item => item.Proportional == true
            && DateOnly.TryParse(item.PeriodStartDate, out var start)
            && $"{start.Year}-{start.Year + 1}" == current.Label).ToList();
        if (matching.GroupBy(item => $"{item.PeriodStartDate}|{item.VacationDefinitionId}|{item.Proportional}|{item.Compensated}", StringComparer.Ordinal)
            .Any(group => group.Count() > 1)) return true;
        var currentStartYear = int.Parse(current.Label.Substring(0, 4), System.Globalization.CultureInfo.InvariantCulture);
        return await db.PeriodosApiBuk.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.IsProportional
                && row.PeriodStartDate.Year == currentStartYear)
            .GroupBy(row => new { row.PeriodStartDate, row.VacationDefinitionId, row.IsProportional, row.Compensated })
            .AnyAsync(group => group.Count() > 1, cancellationToken);
    }

    /// <summary>
    /// Unidad transaccional completa y reintentable sobre un contexto limpio: reaplica el upsert
    /// C3 desde el feed en memoria y registra evidencia/seguimiento en la misma transacción.
    /// No repite llamadas HTTP, no arrastra estado Unchanged entre intentos y no persiste
    /// entidades ajenas a la unidad.
    /// </summary>
    private async Task PersistFeedAndEvidenceAsync(
        IbrDbContext db,
        int employeeId,
        IReadOnlyList<BukEarnedVacation> feed,
        string queryResult,
        bool isComplete,
        int? integrationRunId,
        string? errorDetail,
        IReadOnlySet<long>? trackingIds,
        CancellationToken cancellationToken)
    {
        EnsureOnlyConsolidationChanges(db);
        if (consolidationState is not null)
        {
            // RecordQueryAsync aporta estrategia reintentable, transacción, idempotencia y el
            // reset de evidencia/seguimiento; el delegado reaplica C3 en cada intento.
            await consolidationState.RecordQueryAsync(
                db, employeeId, feed, queryResult, isComplete, integrationRunId, errorDetail,
                cancellationToken, trackingIds,
                preparePersistentFeed: PrepareC3Upsert(employeeId, feed));
            return;
        }

        // Sin seguimiento de consolidación: unidad C3-only con la misma estrategia reintentable.
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            foreach (var entry in db.ChangeTracker.Entries<VacationApiBuk>()
                         .Where(candidate => candidate.Entity.EmployeeId == employeeId).ToList())
            {
                entry.State = EntityState.Detached;
            }

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await UpsertApiPeriodsAsync(db, employeeId, feed, saveChanges: false, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                catch
                {
                    // Commit incierto: el reintento reconstruye C3 desde la base.
                }

                throw;
            }
        });
    }

    /// <summary>
    /// La unidad solo persiste C3, evidencia y seguimiento. Si el contexto trae cambios de otros
    /// tipos, se aborta en lugar de arrastrarlos a la transacción (no se pierden: siguen trackeados).
    /// </summary>
    private static void EnsureOnlyConsolidationChanges(IbrDbContext db)
    {
        var foreign = db.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Where(entry => entry.Entity is not VacationApiBuk
                            and not VacationConsolidationEvidence
                            and not VacationConsolidationTracking)
            .Select(entry => entry.Entity.GetType().Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (foreign.Count > 0)
        {
            throw new InvalidOperationException(
                "La unidad transaccional de consolidación detectó cambios ajenos (" +
                string.Join(", ", foreign) + "); no se persisten para evitar efectos laterales.");
        }
    }

    /// <summary>
    /// Reaplica el espejo C3 del feed en memoria como parte de cada intento reintentable:
    /// descarta el estado del intento anterior (posible rollback) y reconstruye desde la base.
    /// No vuelve a llamar a Buk.
    /// </summary>
    private Func<IbrDbContext, CancellationToken, Task> PrepareC3Upsert(
        int employeeId,
        IReadOnlyList<BukEarnedVacation> feed) =>
        async (context, token) =>
        {
            foreach (var entry in context.ChangeTracker.Entries<VacationApiBuk>()
                         .Where(candidate => candidate.Entity.EmployeeId == employeeId)
                         .ToList())
            {
                entry.State = EntityState.Detached;
            }

            await UpsertApiPeriodsAsync(context, employeeId, feed, saveChanges: false, token);
        };

    /// <summary>Re-sincroniza los seguimientos que el llamador ya tenía materializados.</summary>
    private static async Task ReloadTrackingsAsync(
        IbrDbContext db,
        IReadOnlySet<long> trackingIds,
        CancellationToken cancellationToken)
    {
        if (trackingIds.Count == 0) return;
        foreach (var entry in db.ChangeTracker.Entries<VacationConsolidationTracking>()
                     .Where(candidate => trackingIds.Contains(candidate.Entity.Id))
                     .ToList())
        {
            await entry.ReloadAsync(cancellationToken);
        }
    }

    internal async Task<bool> FetchAndPersistConsolidationFeedAsync(
        IbrDbContext db,
        int connectionId,
        int employeeId,
        int? integrationRunId,
        IReadOnlySet<long> trackingIds,
        CancellationToken cancellationToken)
    {
        if (consolidationState is null)
            throw new InvalidOperationException("El seguimiento de consolidación no está registrado.");

        var feed = await bukApiClient.GetEarnedVacationsAsync(connectionId, employeeId, cancellationToken);
        ApiPeriodSyncResult sync;
        try
        {
            sync = await UpsertApiPeriodsAsync(db, employeeId, feed, saveChanges: false, cancellationToken, classifyOnly: true);
        }
        catch (InvalidOperationException exception)
        {
            await consolidationState.RecordQueryAsync(db, employeeId, feed,
                VacationConsolidationEvidenceResult.Incomplete, isComplete: false, integrationRunId,
                exception.Message, cancellationToken, trackingIds);
            return false;
        }

        if (sync.EmptyWithoutHistory || sync.EmptyWithHistory)
        {
            await PersistFeedAndEvidenceAsync(db, employeeId, feed,
                VacationConsolidationEvidenceResult.Empty, isComplete: sync.EmptyWithoutHistory, integrationRunId,
                sync.EmptyWithHistory ? "Feed vacío inesperado; existe evidencia local preservada." : null,
                trackingIds, cancellationToken);
            await ReloadTrackingsAsync(db, trackingIds, cancellationToken);
            return false;
        }
        if (sync.AmbiguousGroups > 0)
        {
            var trackings = await db.VacationConsolidationTrackings
                .Where(row => trackingIds.Contains(row.Id)).ToListAsync(cancellationToken);
            var ambiguousStarts = await db.PeriodosApiBuk.AsNoTracking()
                .Where(row => row.EmployeeId == employeeId)
                .GroupBy(row => new { row.PeriodStartDate, row.VacationDefinitionId, row.IsProportional, row.Compensated })
                .Where(group => group.Count() > 1)
                .Select(group => group.Key.PeriodStartDate).ToListAsync(cancellationToken);
            foreach (var tracking in trackings)
            {
                var affected = ambiguousStarts.Any(start => start >= tracking.AnniversaryDate
                    && start < tracking.AnniversaryDate.AddYears(1));
                var trackingSet = new HashSet<long> { tracking.Id };
                await PersistFeedAndEvidenceAsync(db, employeeId, feed,
                    affected ? VacationConsolidationEvidenceResult.Ambiguous : VacationConsolidationEvidenceResult.CompleteValid,
                    isComplete: true, integrationRunId,
                    affected ? $"El período {tracking.EarningPeriodId} contiene identidades earned_vacations ambiguas." : null,
                    trackingSet, cancellationToken);
                await ReloadTrackingsAsync(db, trackingSet, cancellationToken);
            }
            // Los trackings ambiguos cambian de estado y no llegan al motor de cierre. Los demás
            // pueden seguir y el motor vuelve a validar evidencia por período.
            return true;
        }

        await PersistFeedAndEvidenceAsync(db, employeeId, feed,
            VacationConsolidationEvidenceResult.CompleteValid, isComplete: true, integrationRunId,
            errorDetail: null, trackingIds, cancellationToken);
        await ReloadTrackingsAsync(db, trackingIds, cancellationToken);
        return true;
    }

    private async Task<ApiPeriodSyncResult> UpsertApiPeriodsAsync(
        IbrDbContext db,
        int employeeId,
        IReadOnlyList<BukEarnedVacation> source,
        bool saveChanges,
        CancellationToken cancellationToken,
        bool classifyOnly = false)
    {
        // En modo clasificación solo se lee y se calcula el resultado (sin tocar el ChangeTracker),
        // para decidir la rama antes de ejecutar la unidad transaccional en un contexto limpio.
        IQueryable<VacationApiBuk> existingQuery = classifyOnly
            ? db.PeriodosApiBuk.AsNoTracking()
            : db.PeriodosApiBuk;
        var existing = await existingQuery
            .Where(period => period.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);
        if (source.Count == 0)
        {
            // Una respuesta vacía puede ser legítima para un ingreso sin devengos, pero si ya
            // existe evidencia previa no se elimina: se conserva el espejo hasta tener una lectura
            // completa y válida. La corrida puede reintentarse sin pérdida.
            if (existing.Count > 0)
            {
                logger.LogWarning(
                    "EmployeeID {EmployeeId}: feed earned_vacations vacío inesperado; se conserva la evidencia previa ({Count} filas) y se omiten motores contables.",
                    employeeId, existing.Count);
                return new ApiPeriodSyncResult(0, 0, existing.Count, 0,
                    EmptyWithHistory: true);
            }
            logger.LogInformation(
                "EmployeeID {EmployeeId}: feed earned_vacations vacío válido sin evidencia previa; no hay cambios que aplicar.",
                employeeId);
            return new ApiPeriodSyncResult(0, 0, 0, 0, EmptyWithoutHistory: true);
        }

        // Una fecha inválida impide establecer la identidad. Se rechaza antes de tocar el contexto.
        var normalized = new List<(BukEarnedVacation Item, DateOnly Start, DateOnly? EarnedAt, DateOnly? Expiration)>();
        foreach (var item in source)
        {
            var start = ParseDate(item.PeriodStartDate);
            if (start is null)
            {
                logger.LogError(
                    "EmployeeID {EmployeeId}: earned_vacations contiene PeriodStartDate inválido; se conserva el feed local completo. FailureStage={FailureStage}.",
                    employeeId, "PayloadValidation");
                throw new InvalidOperationException($"EmployeeID {employeeId}: earned_vacations contiene PeriodStartDate inválido; se conserva la evidencia previa.");
            }
            normalized.Add((item, start.Value, ParseDate(item.EarnedAt), ParseDate(item.ExpirationDate)));
        }

        static string Identity(DateOnly start, int? definitionId, bool proportional, bool compensated) =>
            $"{start:yyyy-MM-dd}|{definitionId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null"}|{proportional}|{compensated}";
        static string SourceSignature((BukEarnedVacation Item, DateOnly Start, DateOnly? EarnedAt, DateOnly? Expiration) row) =>
            string.Join('|', row.Item.EarnedDays.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
                row.Start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                row.Item.VacationDefinitionId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null",
                row.Item.Proportional ?? false, row.Item.Compensated ?? false,
                row.EarnedAt?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "null",
                row.Expiration?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "null");
        static string ExistingSignature(VacationApiBuk row) =>
            string.Join('|', row.EarnedDays.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
                row.PeriodStartDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                row.VacationDefinitionId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null",
                row.IsProportional, row.Compensated,
                row.EarnedAt?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "null",
                row.ExpirationDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "null");
        static string Fingerprint(IEnumerable<string> signatures) =>
            string.Join("\n", signatures.Order(StringComparer.Ordinal));

        var sourceGroups = normalized.GroupBy(row => Identity(row.Start, row.Item.VacationDefinitionId,
                row.Item.Proportional ?? false, row.Item.Compensated ?? false))
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var existingGroups = existing.GroupBy(row => Identity(row.PeriodStartDate, row.VacationDefinitionId,
                row.IsProportional, row.Compensated))
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var ambiguousKeys = sourceGroups.Where(pair => pair.Value.Count > 1).Select(pair => pair.Key)
            .Concat(existingGroups.Where(pair => pair.Value.Count > 1).Select(pair => pair.Key))
            .ToHashSet(StringComparer.Ordinal);
        var newAmbiguous = 0;
        var changedAmbiguous = 0;
        foreach (var key in ambiguousKeys)
        {
            var sourceFingerprint = Fingerprint(sourceGroups.GetValueOrDefault(key, []).Select(SourceSignature));
            var existingFingerprint = Fingerprint(existingGroups.GetValueOrDefault(key, []).Select(ExistingSignature));
            if (existingFingerprint.Length == 0) newAmbiguous++;
            else if (!string.Equals(sourceFingerprint, existingFingerprint, StringComparison.Ordinal)) changedAmbiguous++;
        }

        if (ambiguousKeys.Count > 0)
        {
            logger.LogWarning(
                "EmployeeID {EmployeeId}: se preservan {AmbiguousGroups} grupos earned_vacations ambiguos ({NewGroups} nuevos, {ChangedGroups} con evidencia cambiada), claves {GroupKeys}; se omiten onboarding y derechos del período ambiguo, y se procesan truncas actuales únicamente si su identidad es inequívoca.",
                employeeId, ambiguousKeys.Count, newAmbiguous, changedAmbiguous,
                string.Join(", ", ambiguousKeys.Order(StringComparer.Ordinal).Take(50)));
        }

        var syncedAt = clock.UtcStamp();
        var existingByKey = existingGroups
            .Where(pair => pair.Value.Count == 1 && !ambiguousKeys.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value[0], StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var inserted = 0;
        var updated = 0;
        var unchanged = 0;
        foreach (var row in normalized)
        {
            var item = row.Item;
            var key = Identity(row.Start, item.VacationDefinitionId, item.Proportional ?? false, item.Compensated ?? false);
            if (ambiguousKeys.Contains(key)) continue;
            seen.Add(key);
            if (!existingByKey.TryGetValue(key, out var entity))
            {
                if (!classifyOnly)
                {
                    db.PeriodosApiBuk.Add(new VacationApiBuk
                    {
                        EmployeeId = employeeId,
                        VacationDefinitionId = item.VacationDefinitionId,
                        PeriodStartDate = row.Start,
                        PeriodEndDate = row.Start.AddYears(1).AddDays(-1),
                        EarnedDays = item.EarnedDays,
                        IsProportional = item.Proportional ?? false,
                        EarnedAt = row.EarnedAt,
                        Compensated = item.Compensated ?? false,
                        ExpirationDate = row.Expiration,
                        SyncedAt = syncedAt,
                    });
                }

                inserted++;
                continue;
            }

            var changed = decimal.Round(entity.EarnedDays, 4, MidpointRounding.AwayFromZero)
                    != decimal.Round(item.EarnedDays, 4, MidpointRounding.AwayFromZero)
                || entity.PeriodEndDate != row.Start.AddYears(1).AddDays(-1)
                || entity.EarnedAt != row.EarnedAt
                || entity.ExpirationDate != row.Expiration;
            if (!changed) { unchanged++; continue; }
            if (!classifyOnly)
            {
                entity.EarnedDays = item.EarnedDays;
                entity.PeriodEndDate = row.Start.AddYears(1).AddDays(-1);
                entity.EarnedAt = row.EarnedAt;
                entity.ExpirationDate = row.Expiration;
                entity.SyncedAt = syncedAt;
            }

            updated++;
        }

        // En una conciliación parcial no se infiere ausencia para ningún grupo histórico.
        var stale = ambiguousKeys.Count > 0
            ? []
            : existing.Where(row => !seen.Contains(Identity(row.PeriodStartDate,
                row.VacationDefinitionId, row.IsProportional, row.Compensated))).ToList();
        if (!classifyOnly)
            db.PeriodosApiBuk.RemoveRange(stale);

        if (saveChanges && !classifyOnly)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        return new ApiPeriodSyncResult(inserted, updated, unchanged, stale.Count,
            AmbiguousGroups: ambiguousKeys.Count,
            NewAmbiguousGroups: newAmbiguous,
            ChangedAmbiguousGroups: changedAmbiguous);
    }

    private sealed record ApiPeriodSyncResult(
        int Inserted,
        int Updated,
        int Unchanged,
        int Deleted,
        int AmbiguousGroups = 0,
        int NewAmbiguousGroups = 0,
        int ChangedAmbiguousGroups = 0,
        bool EmptyWithoutHistory = false,
        bool EmptyWithHistory = false);

    /// <summary>
    /// <summary>
    /// Ejecuta una lectura de Buk capturando su error en el resultado (la cancelación sí se deja
    /// pasar): permite lanzar <c>earned_vacations</c> y <c>vacations_available</c> juntas con
    /// <c>Task.WhenAll</c> y aislar el fallo de cada una sin perder la otra.
    /// </summary>
    private static async Task<(T? Value, Exception? Error)> CaptureAsync<T>(Func<Task<T?>> action, CancellationToken cancellationToken)
    {
        try
        {
            return (await action(), null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return (default, exception);
        }
    }

    public async Task<int> SyncDefinitionsAsync(int connectionId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await UpsertDefinitionsAsync(db, connectionId, cancellationToken);
    }

    private async Task<int> UpsertDefinitionsAsync(IbrDbContext db, int connectionId, CancellationToken cancellationToken)
    {
        var source = await bukApiClient.GetVacationDefinitionsAsync(connectionId, cancellationToken);
        if (source.Count == 0) return 0;

        var ids = source.Select(item => item.Id).ToArray();
        var existing = await db.VacationDefinitions
            .Where(definition => ids.Contains(definition.DefinitionId))
            .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);
        var syncedAt = clock.UtcStamp();
        var changed = 0;

        foreach (var item in source)
        {
            if (!existing.TryGetValue(item.Id, out var definition))
            {
                definition = new VacationDefinition { DefinitionId = item.Id };
                db.VacationDefinitions.Add(definition);
            }

            definition.Code = item.Code?.Trim() ?? string.Empty;
            definition.Name = item.Name?.Trim() ?? string.Empty;
            definition.VacationTypeCode = item.VacationType?.Code?.Trim();
            definition.VacationTypeName = item.VacationType?.Name?.Trim();
            definition.LastSyncAt = syncedAt;
            changed++;
        }

        await db.SaveChangesAsync(cancellationToken);
        // La escritura ya está confirmada: se invalida la caché para que la siguiente lectura
        // cargue los valores nuevos. Es el único punto de escritura de definiciones.
        definitionCache?.Invalidate();
        cacheRefreshSignal?.NotifyRefreshed();
        logger.LogInformation("Definiciones de vacaciones sincronizadas: {Count}.", changed);
        return changed;
    }

    /// <summary>
    /// Sincroniza las solicitudes de Buk aplicando relevancia por <c>RequestedAt</c>: el cron
    /// procesa lo solicitado en los últimos meses y, además, toda solicitud local pendiente,
    /// en auditoría o con goce futuro. Procesa todos los estados, de modo que las transiciones
    /// a aprobada, rechazada o cancelada se reflejan sobre la fila local. La ausencia solo se
    /// confirma con una consulta individual: un filtro/ventana de la API, un hueco de paginación
    /// o un fallo transitorio nunca marcan auditoría.
    /// </summary>
    private async Task<RequestUpsertResult> UpsertRequestsAsync(
        IbrDbContext db,
        int connectionId,
        IReadOnlyList<BukVacationRequest> source,
        IReadOnlySet<int> localEmployeeIds,
        DateOnly? insertCutoff,
        DateOnly today,
        DateOnly? relevanceFrom,
        bool verifyMissingAgainstBuk,
        CancellationToken cancellationToken)
    {
        // La paginación paralela puede repetir filas si el feed cambia entre páginas: deduplicar.
        var inScope = source
            .Where(request => localEmployeeIds.Contains(request.EmployeeId))
            .GroupBy(request => request.Id)
            .Select(group => group.Last())
            .ToList();

        var localRequests = await db.VacationRequests
            .Where(request => localEmployeeIds.Contains(request.EmployeeId))
            .ToListAsync(cancellationToken);
        var existing = localRequests.ToDictionary(request => request.VacationId);

        // Excepciones a la ventana por RequestedAt: lo que ya seguimos localmente no se abandona.
        var exceptionalIds = localRequests
            .Where(request => request.RequiereAuditoria == true || IsPendingStatus(request.Status))
            .Select(request => request.VacationId)
            .ToHashSet();

        // Una fila del feed es relevante si se solicitó dentro de la ventana, si su goce es
        // futuro/vigente, o si corresponde a una solicitud local que ya estamos siguiendo.
        var relevantLocalIds = localRequests
            .Where(request => IsRelevant(request, today, relevanceFrom))
            .Select(request => request.VacationId)
            .ToHashSet();

        var selected = inScope
            .Where(request => relevanceFrom is null
                              || exceptionalIds.Contains(request.Id)
                              || relevantLocalIds.Contains(request.Id)
                              || IsRelevant(request, today, relevanceFrom.Value))
            .ToList();
        var presentIds = selected.Select(request => request.Id).ToHashSet();

        var changed = 0;
        var missing = 0;
        var employeeIds = new HashSet<int>();
        var reconciliationEmployeeIds = new HashSet<int>();
        var months = new HashSet<(int Year, int Month)>();
        var pendientes = 0;
        var detectedAt = clock.UtcStamp();

        foreach (var sourceRequest in selected)
        {
            var start = ParseDate(sourceRequest.StartDate);
            var end = ParseDate(sourceRequest.EndDate);
            if (start is null || end is null) continue;
            reconciliationEmployeeIds.Add(sourceRequest.EmployeeId);

            if (!existing.TryGetValue(sourceRequest.Id, out var request))
            {
                if (insertCutoff is { } corte && start.Value < corte) continue;

                // Nunca importar historia antigua que no sea relevante (solicitud vieja y goce pasado).
                if (!IsRelevant(sourceRequest, today, relevanceFrom)) continue;

                request = new VacationRequest
                {
                    VacationId = sourceRequest.Id,
                    CreatedAt = clock.UtcStamp(),
                };
                db.VacationRequests.Add(request);
                existing[request.VacationId] = request;
            }

            if (!ApplyBukRequest(request, sourceRequest, start.Value, end.Value)) continue;

            changed++;
            employeeIds.Add(request.EmployeeId);
            AddMonths(months, start.Value, end.Value);
            pendientes++;
            if (pendientes >= SaveBatchSize)
            {
                await db.SaveChangesAsync(cancellationToken);
                pendientes = 0;
            }
        }

        if (pendientes > 0) await db.SaveChangesAsync(cancellationToken);

        // Verificación de ausencias para lo que seguimos localmente. No se toca el histórico
        // cerrado (rechazadas/canceladas) ni solicitudes fuera de la relevancia.
        foreach (var local in localRequests)
        {
            if (presentIds.Contains(local.VacationId)) continue;
            if (IsClosedStatus(local.Status)) continue;
            if (!IsRelevant(local, today, relevanceFrom)) continue;
            reconciliationEmployeeIds.Add(local.EmployeeId);

            if (verifyMissingAgainstBuk)
            {
                BukVacationRequest? confirmed;
                try
                {
                    confirmed = await bukApiClient.GetRequestedVacationAsync(
                        connectionId, local.VacationId, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    // Fallo transitorio: se conserva la solicitud y se reintenta en la próxima corrida.
                    logger.LogWarning(
                        exception,
                        "No se pudo verificar en Buk la solicitud {VacationId}; se conserva sin cambios.",
                        local.VacationId);
                    continue;
                }

                if (confirmed is not null && confirmed.EmployeeId == local.EmployeeId)
                {
                    // Aparece en la consulta individual: era un hueco de paginación/filtro.
                    var confirmedStart = ParseDate(confirmed.StartDate);
                    var confirmedEnd = ParseDate(confirmed.EndDate);
                    if (confirmedStart is not null && confirmedEnd is not null
                        && ApplyBukRequest(local, confirmed, confirmedStart.Value, confirmedEnd.Value))
                    {
                        changed++;
                        employeeIds.Add(local.EmployeeId);
                        AddMonths(months, confirmedStart.Value, confirmedEnd.Value);
                        pendientes++;
                        if (pendientes >= SaveBatchSize)
                        {
                            await db.SaveChangesAsync(cancellationToken);
                            pendientes = 0;
                        }
                    }
                    continue;
                }

                if (confirmed is not null)
                {
                    // Existe, pero para otro colaborador: no es una ausencia confirmada.
                    logger.LogWarning(
                        "Buk devolvió la solicitud {VacationId} para el empleado {EmployeeId}, distinto del local {LocalEmployeeId}.",
                        local.VacationId, confirmed.EmployeeId, local.EmployeeId);
                    continue;
                }
            }

            // Ausencia confirmada (404) o feed completo sin verificación individual.
            missing++;
            if (local.RequiereAuditoria == true) continue;

            local.RequiereAuditoria = true;
            local.FechaDeteccionAnulacion = detectedAt;
            employeeIds.Add(local.EmployeeId);
            AddMonths(months, local.StartDate, local.EndDate);
            pendientes++;
            if (pendientes >= SaveBatchSize)
            {
                await db.SaveChangesAsync(cancellationToken);
                pendientes = 0;
            }
        }

        if (pendientes > 0) await db.SaveChangesAsync(cancellationToken);

        return new RequestUpsertResult(changed, missing, employeeIds, months, reconciliationEmployeeIds);
    }

    private static bool IsPendingStatus(string? status) =>
        status is not null
        && (status.Trim().Equals("submitted", StringComparison.OrdinalIgnoreCase)
            || status.Trim().Equals("pre_approved", StringComparison.OrdinalIgnoreCase)
            || status.Trim().Equals("signature_required", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Copia los campos de Buk sobre la fila local y devuelve true solo si algo cambió. La
    /// auditoría se limpia siempre que la solicitud exista en Buk, también en rechazos/cancelaciones.
    /// </summary>
    private static bool ApplyBukRequest(
        VacationRequest target,
        BukVacationRequest source,
        DateOnly start,
        DateOnly end)
    {
        var status = source.Status?.Trim() ?? string.Empty;
        var changed = false;

        if (target.EmployeeId != source.EmployeeId) { target.EmployeeId = source.EmployeeId; changed = true; }
        if (target.StartDate != start) { target.StartDate = start; changed = true; }
        if (target.EndDate != end) { target.EndDate = end; changed = true; }
        if (target.CalendarDays != source.CalendarDays) { target.CalendarDays = source.CalendarDays; changed = true; }
        if (target.WorkingDays != source.WorkingDays) { target.WorkingDays = source.WorkingDays; changed = true; }
        if (!string.Equals(target.Status, status, StringComparison.Ordinal)) { target.Status = status; changed = true; }
        if (target.VacationTypeId != source.VacationTypeId) { target.VacationTypeId = source.VacationTypeId; changed = true; }
        if (target.RequestedAt != source.RequestedAt) { target.RequestedAt = source.RequestedAt; changed = true; }
        if (target.ApprovedAt != source.ApprovedAt) { target.ApprovedAt = source.ApprovedAt; changed = true; }
        if (target.RequiereAuditoria != false) { target.RequiereAuditoria = false; changed = true; }
        if (target.FechaDeteccionAnulacion is not null) { target.FechaDeteccionAnulacion = null; changed = true; }

        return changed;
    }

    /// <summary>Fecha mínima de <c>RequestedAt</c> que se considera relevante en el cron.</summary>
    private DateOnly RequestRelevanceFrom(DateOnly today) =>
        today.AddMonths(-Math.Max(1, options.Value.VacationRequestLookbackMonths));

    /// <summary>Relevancia de una fila del feed de Buk.</summary>
    private static bool IsRelevant(BukVacationRequest request, DateOnly today, DateOnly? relevanceFrom)
    {
        if (relevanceFrom is null) return true;
        if (HasFutureEnjoyment(ParseDate(request.EndDate), today)) return true;
        return IsRequestedOnOrAfter(request.RequestedAt, relevanceFrom.Value);
    }

    /// <summary>
    /// Relevancia de una solicitud local ya conocida. Se conserva el seguimiento de pendientes,
    /// auditoría y goce futuro aunque hayan sido solicitadas antes de la ventana.
    /// </summary>
    private static bool IsRelevant(VacationRequest request, DateOnly today, DateOnly? relevanceFrom)
    {
        if (relevanceFrom is null) return true;
        if (request.RequiereAuditoria == true || IsPendingStatus(request.Status)) return true;
        if (HasFutureEnjoyment(request.EndDate, today)) return true;
        return IsRequestedOnOrAfter(request.RequestedAt, relevanceFrom.Value);
    }

    private static bool HasFutureEnjoyment(DateOnly? end, DateOnly today) => end is { } value && value >= today;

    private static bool IsRequestedOnOrAfter(DateTime? requestedAt, DateOnly from) =>
        requestedAt is { } value && DateOnly.FromDateTime(value) >= from;

    private static bool IsClosedStatus(string? status) =>
        status is not null
        && (status.Equals("rejected", StringComparison.OrdinalIgnoreCase)
            || status.Equals("cancelled", StringComparison.OrdinalIgnoreCase)
            || status.Equals("canceled", StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<BukEarnedVacation> ExcludeClosedProportional(
        IReadOnlyList<BukEarnedVacation> source,
        IReadOnlySet<string> closedPeriods)
    {
        if (closedPeriods.Count == 0) return source;

        return source
            .Where(item =>
            {
                if (item.Proportional != true) return true;
                var start = ParseDate(item.PeriodStartDate);
                if (start is null) return true;
                return !closedPeriods.Contains($"{start.Value.Year}-{start.Value.Year + 1}");
            })
            .ToList();
    }

    private void LogCloseResult(int employeeId, VacationPeriodCloseV2Result close)
    {
        if (close.SkippedByConfidence > 0)
        {
            logger.LogInformation(
                "EmployeeID {EmployeeId}: cierre V2 omitido por baja confianza/revisión.",
                employeeId);
        }

        foreach (var warning in close.Warnings)
        {
            logger.LogWarning(
                "EmployeeID {EmployeeId}: cierre V2 no aplicado: {Warning}",
                employeeId,
                warning);
        }
    }

    private async Task<IReadOnlyCollection<int>> ProcessAllBukPostingAsync(CancellationToken cancellationToken)
    {
        if (bukPosting is null || bukLedger?.Value.Enabled != true) return [];

        try
        {
            var result = await bukPosting.ProcessAsync(employeeId: null, cancellationToken);
            if (!result.Enabled) return [];

            logger.LogInformation(
                "Posting Buk V2 (todos): evaluadas {Evaluated}, publicadas {Posted}, " +
                "reversos {Reversed}, reservas {Reserved}, revisión {Review}, omitidas {Skipped}.",
                result.Evaluated,
                result.Posted,
                result.Reversed,
                result.Reserved,
                result.Review,
                result.Skipped);

            return result.Items
                .Where(item => item.Action is VacationBukPostingAction.Posted
                    or VacationBukPostingAction.Reversed
                    or VacationBukPostingAction.Reserved)
                .Select(item => item.EmployeeId)
                .Distinct()
                .ToList();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(
                exception,
                "Error publicando solicitudes Buk en el Ledger V2 (todos).");
            return [];
        }
    }

    private async Task ProcessBukPostingAsync(
        IReadOnlyCollection<int> employeeIds,
        CancellationToken cancellationToken)
    {
        if (bukPosting is null || bukLedger?.Value.Enabled != true) return;

        foreach (var employeeId in employeeIds.Distinct())
        {
            try
            {
                var result = await bukPosting.ProcessAsync(employeeId, cancellationToken);
                if (!result.Enabled) continue;

                logger.LogInformation(
                    "EmployeeID {EmployeeId}: posting Buk V2 evaluado {Evaluated}, publicados {Posted}, " +
                    "reversos {Reversed}, reservas {Reserved}, revisión {Review}, omitidos {Skipped}.",
                    employeeId,
                    result.Evaluated,
                    result.Posted,
                    result.Reversed,
                    result.Reserved,
                    result.Review,
                    result.Skipped);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(
                    exception,
                    "EmployeeID {EmployeeId}: error publicando solicitudes Buk en el Ledger V2.",
                    employeeId);
            }
        }
    }

    private void LogOnboardingResult(int employeeId, VacationEmployeeLedgerOnboardingResult result)
    {
        if (!result.Onboarded)
        {
            if (result.Outcome is VacationEmployeeOnboardingOutcome.IncompatibilidadPeriodo
                or VacationEmployeeOnboardingOutcome.RequiereRevision)
            {
                logger.LogWarning(
                    "EmployeeID {EmployeeId}: onboarding V2 omitido ({Outcome}): {Reason}",
                    employeeId,
                    result.Outcome,
                    result.Reason ?? result.Kind);
            }
            else
            {
                logger.LogInformation(
                    "EmployeeID {EmployeeId}: onboarding V2 no generado ({Outcome}): {Reason}",
                    employeeId,
                    result.Outcome,
                    result.Reason ?? result.Kind);
            }
            return;
        }

        logger.LogInformation(
            "EmployeeID {EmployeeId}: onboarding V2 generado ({Outcome}, {Kind}, vínculo {Vinculo}, " +
            "períodos {Periods}, devengos {Movements}).",
            employeeId,
            result.Outcome,
            result.Kind,
            result.VinculoLaboralId,
            result.PeriodsCreated,
            result.MovementsCreated);

        if (!string.IsNullOrWhiteSpace(result.NormalizationDetail))
        {
            logger.LogWarning(
                "EmployeeID {EmployeeId}: normalización de período aplicada en onboarding V2: {Detail}",
                employeeId,
                result.NormalizationDetail);
        }

        foreach (var warning in result.Warnings)
        {
            logger.LogWarning(
                "EmployeeID {EmployeeId}: incorporación V2 incompleta: {Warning}",
                employeeId,
                warning);
        }
    }

    private static string? JoinIds(IReadOnlyCollection<int>? ids) =>
        ids is { Count: > 0 } ? string.Join(", ", ids.Order()) : null;

    private void LogTruncasResult(int employeeId, VacationBukTruncasResult result)
    {
        if (result.RequiresReview)
        {
            logger.LogWarning(
                "EmployeeID {EmployeeId}: truncas V2 {Period} requieren revisión. Buk {Expected:0.##}, " +
                "reconocidas {Recognized:0.##}. {Reason}",
                employeeId, result.Period, result.Expected, result.PreviouslyRecognized, result.ReviewReason);
        }

        if (!result.Posted) return;

        logger.LogInformation(
            "EmployeeID {EmployeeId}: truncas V2 {Period} ajustadas en {Delta:0.##} " +
            "(Buk {Expected:0.##}, reconocidas {Recognized:0.##}).",
            employeeId,
            result.Period,
            result.Delta,
            result.Expected,
            result.PreviouslyRecognized);
    }

    private void LogProjectionBlocks(IReadOnlyDictionary<int, string> blockedEmployees)
    {
        foreach (var (employeeId, reason) in blockedEmployees)
            logger.LogWarning("Ledger V2 no se reproyectó para EmployeeID {EmployeeId}: {Reason}", employeeId, reason);
    }

    private static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParse(value, out var date) ? date : null;

    private static void AddMonths(
        ISet<(int Year, int Month)> months,
        DateOnly start,
        DateOnly end)
    {
        var cursor = new DateOnly(start.Year, start.Month, 1);
        var limit = new DateOnly(end.Year, end.Month, 1);
        while (cursor <= limit)
        {
            months.Add((cursor.Year, cursor.Month));
            cursor = cursor.AddMonths(1);
        }
    }

    /// <summary>
    /// Traduce <c>vacations_available</c> a los tres campos de <c>Empleados</c> conservando los
    /// valores originales de Buk (incluidos negativos). Un array vacío es un saldo cero legítimo;
    /// una respuesta ausente, nula, de otro colaborador o con una bolsa mal formada devuelve false
    /// y quien llama mantiene el saldo previo.
    /// </summary>
    private static bool TryMapBalances(
        int employeeId,
        BukVacationsAvailable? available,
        out decimal saldoActual,
        out decimal saldoLegales,
        out decimal saldoVencidas)
    {
        saldoActual = 0m;
        saldoLegales = 0m;
        saldoVencidas = 0m;

        if (available is null) return false;
        if (available.EmployeeId is null || available.EmployeeId.Value != employeeId) return false;

        var stocks = available.Vacations;
        if (stocks is null) return false;
        if (stocks.Any(stock => string.IsNullOrWhiteSpace(stock.Name))) return false;

        // Sin bolsas: Buk representa un saldo cero con un array vacío, no con un error.
        if (stocks.Count == 0) return true;

        saldoActual = stocks.Sum(stock => stock.Stock);
        saldoLegales = Stock(stocks, VacationDefinition.TipoLegales);
        saldoVencidas = Stock(stocks, VacationDefinition.TipoLegalesVencidas);
        return true;
    }

    /// <summary>Stock exacto de una bolsa de <c>vacations_available</c> por su nombre.</summary>
    private static decimal Stock(IReadOnlyList<BukVacationStock> stocks, string name) =>
        stocks.Where(stock => string.Equals(stock.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase))
            .Sum(stock => stock.Stock);

    private readonly record struct RequestUpsertResult(
        int Changed,
        int Missing,
        IReadOnlyCollection<int> EmployeeIds,
        IReadOnlyCollection<(int Year, int Month)> Months,
        IReadOnlyCollection<int> ReconciliationEmployeeIds);

    private readonly record struct BalanceSyncResult(
        int Processed,
        int Updated,
        int Skipped,
        int Failed,
        int OmittedFutureHire = 0,
        string? OmittedFutureHireIds = null,
        IReadOnlyCollection<int>? FailedIds = null);
}

