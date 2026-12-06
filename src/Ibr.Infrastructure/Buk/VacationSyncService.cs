using Ibr.Application.Buk;
using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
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
    IVacationBukLedgerPostingService? bukPosting = null) : IVacationSyncService
{
    /// <summary>Solicitudes por transacción para no bloquear <c>Solicitudes_Vacaciones</c> toda la corrida.</summary>
    private const int SaveBatchSize = 100;

    public async Task<VacationSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default)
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
        var omittedFutureHires = eligibility.OmittedFutureHires;
        EndStage(
            eligibilityTimer,
            $"pasada {(isFullPass ? "completa" : "incremental")}; elegibles {targetIds.Count}; " +
            $"omitidos por ingreso futuro {omittedFutureHires.Count}.");

        var earnedTargetIds = isFullPass
            ? targetIds
            : await FindNewVinculoTargetsAsync(db, targetIds, cancellationToken);
        if (!isFullPass)
        {
            logger.LogInformation(
                "Vacaciones: ciclo incremental; earned_vacations se leerá solo para {Count} vínculo(s) nuevo(s).",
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
            connectionId, earnedTargetIds, today, closeService, cancellationToken);
        var periods = employeeSync.Periods;
        var ledgerUpdated = employeeSync.LedgerUpdated;
        var projectionIds = employeeSync.ProjectionIds;
        var failed = employeeSync.FailedIds;
        var processed = employeeSync.Processed;
        var requests = 0;

        var reconciliation = default(PlanReconciliationResult);
        var requestsTimer = BeginStage("solicitudes Buk");
        IReadOnlyCollection<int> requestEmployeeIds = [];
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
            EndStage(
                requestsTimer,
                $"cambiadas {upsert.Changed}; ausentes {upsert.Missing}; colaboradores {requestEmployeeIds.Count}.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            EndStage(requestsTimer, $"error: {exception.Message}");
            logger.LogError(exception, "Error sincronizando solicitudes nuevas y sus planes.");
        }

        if (requestEmployeeIds.Count > 0)
        {
            var reconciliationTimer = BeginStage("conciliación de planes");
            try
            {
                reconciliation = await VacationPlanReconciler.ReconcileAsync(
                    db, requestEmployeeIds, clock, cancellationToken);
                EndStage(
                    reconciliationTimer,
                    $"creados {reconciliation.Created}; confirmados {reconciliation.Confirmed}; " +
                    $"eliminados {reconciliation.Deleted}; reabiertos {reconciliation.Reopened}.");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                EndStage(reconciliationTimer, $"error: {exception.Message}");
                logger.LogError(exception, "Error conciliando planes de vacaciones.");
            }
        }
        else
        {
            logger.LogInformation("Vacaciones: etapa «conciliación de planes» omitida (sin solicitudes cambiadas).");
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
            .Distinct()
            .ToList();
        if (projectionTargets.Count > 0)
        {
            var projectionTimer = BeginStage("proyección V2 a LedgerFinal");
            await VacationOfficialLedgerProjection.SynchronizeAsync(
                db, projectionTargets, today, clock, cancellationToken);
            EndStage(projectionTimer, $"colaboradores proyectados {projectionTargets.Count}.");
        }
        else
        {
            logger.LogInformation("Vacaciones: etapa «proyección V2 a LedgerFinal» omitida (sin cambios).");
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
            "Sincronización de vacaciones completada en {ElapsedMs} ms. Pasada: {Pass}. Objetivo: {Targets} activos. Omitidos por ingreso futuro: {Omitted}. Procesados: {Processed}. Fallidos: {Failed} [{FailedIds}]. Truncas ApiBuk: {Periods}. Solicitudes nuevas: {Requests}. C4 actualizados: {Ledger}. Planes: {Created} creados, {Adjusted} ajustados, {Confirmed} confirmados, {Deleted} eliminados, {Reopened} reabiertos. Saldos Buk: {BalancesProcessed} procesados, {BalancesUpdated} actualizados, {BalancesSkipped} omitidos, {BalancesFailed} fallidos [{BalancesFailedIds}], {BalancesOmitted} omitidos por ingreso futuro.",
            syncWatch.ElapsedMilliseconds, isFullPass ? "completa" : "incremental",
            targetIds.Count, omittedFutureHires.Count, processed, failed.Count, failedIds, periods, requests, ledgerUpdated,
            reconciliation.Created, reconciliation.Adjusted, reconciliation.Confirmed, reconciliation.Deleted, reconciliation.Reopened,
            balances.Processed, balances.Updated, balances.Skipped, balances.Failed, balancesFailedIds, balances.OmittedFutureHire);
        return new VacationSyncResult(
            periods, requests, 0, ledgerUpdated, failed.Count, failedIds,
            balances.Processed, balances.Updated, balances.Skipped, balances.Failed,
            balances.OmittedFutureHire, balances.OmittedFutureHireIds,
            omittedFutureHires.Count, omittedIds, balancesFailedIds);
    }

    private async Task<EmployeeSyncOutcome> SyncEmployeesAsync(
        int connectionId,
        IReadOnlyList<int> targetIds,
        DateOnly today,
        IVacationMovementService closeService,
        CancellationToken cancellationToken)
    {
        if (targetIds.Count == 0)
        {
            logger.LogInformation("Vacaciones: etapa «earned_vacations y V2 por colaborador» omitida (sin objetivos).");
            return new EmployeeSyncOutcome(0, 0, 0, [], []);
        }

        var periods = 0;
        var ledgerUpdated = 0;
        var processed = 0;
        var failed = new ConcurrentQueue<int>();
        var projectionIds = new ConcurrentDictionary<int, byte>();
        var concurrency = Math.Clamp(options.Value.MaxDegreeOfParallelism, 1, 16);
        DateOnly? cutoff = null;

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

                    var earnedTask = CaptureAsync(
                        async () => (IReadOnlyList<BukEarnedVacation>?)await bukApiClient.GetEarnedVacationsAsync(connectionId, employeeId, token),
                        token);
                    var (earned, earnedError) = await earnedTask;

                    var stagedPeriods = 0;
                    var stagedLedger = false;
                    var ok = true;

                    if (earnedError is not null)
                    {
                        logger.LogError(earnedError, "EmployeeID {EmployeeId}: error sincronizando Vacaciones_ApiBuk.", employeeId);
                        ok = false;
                    }
                    else
                    {
                        try
                        {
                            stagedPeriods = await UpsertApiPeriodsAsync(
                                worker, employeeId, FilterCronRows(earned!, cutoff), incremental: true, saveChanges: false, token);

                            var onboardingEvidence = earned!;
                            var onboarding = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                                worker, closeService, employeeId, onboardingEvidence,
                                today, clock.UtcStamp(), token);
                            LogOnboardingResult(employeeId, onboarding);

                            var close = await VacationPeriodCloseV2.ApplyAsync(
                                worker, closeService, employeeId, today, clock.UtcStamp(), token);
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
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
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
                        logger.LogError(exception, "EmployeeID {EmployeeId}: error guardando los cambios de vacaciones.", employeeId);
                        ok = false;
                    }

                    if (stagedLedger) Interlocked.Increment(ref ledgerUpdated);
                    Interlocked.Add(ref periods, stagedPeriods);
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
            periods, processed, ledgerUpdated, failed.ToArray(), projectionIds.Keys.ToArray());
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
        IReadOnlyCollection<int> ProjectionIds);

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

    private sealed record FutureHire(int EmployeeId, DateOnly HireDate);

    private sealed record ActiveEmployeesEligibility(
        IReadOnlyList<int> Eligible,
        IReadOnlyList<FutureHire> OmittedFutureHires);

    public async Task<VacationSyncResult> SyncEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employee = await db.Employees.FirstOrDefaultAsync(candidate => candidate.EmployeeId == employeeId, cancellationToken)
            ?? throw new InvalidOperationException($"No existe el colaborador #{employeeId}; no es un Id de Buk conocido por esta conexión.");

        // Escaneo manual (Remuneraciones): SE TRAE TODO EL HISTÓRICO de earned_vacations sin la
        // optimización del cron; es el camino para conciliar de fondo un caso con discrepancias.
        // Las dos lecturas de Buk son independientes: salen en paralelo y todo se guarda UNA vez.
        var earnedTask = bukApiClient.GetEarnedVacationsAsync(connectionId, employeeId, cancellationToken);
        var availableTask = bukApiClient.GetAvailableVacationsAsync(connectionId, employeeId, cancellationToken);
        await Task.WhenAll(earnedTask, availableTask);
        var earned = earnedTask.Result;
        var today = clock.PeruToday();
        var closeService = movementService ?? new VacationMovementService(
            dbContextFactory, VacationSystemWriteGuard.Instance, clock);

        var periods = await UpsertApiPeriodsAsync(db, employeeId, earned, incremental: false, saveChanges: false, cancellationToken);

        var onboardingEvidence = earned;
        var onboarding = await VacationEmployeeLedgerOnboarding.ApplyAsync(
            db, closeService, employeeId, onboardingEvidence,
            today, clock.UtcStamp(), cancellationToken);
        LogOnboardingResult(employeeId, onboarding);

        var close = await VacationPeriodCloseV2.ApplyAsync(
            db, closeService, employeeId, today, clock.UtcStamp(), cancellationToken);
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
        await VacationOfficialLedgerProjection.SynchronizeAsync(
            db, [employeeId], today, clock, cancellationToken);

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
            BalancesFailedIds: balanceApplied ? null : employeeId.ToString());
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
    /// Espejo de <c>earned_vacations</c> en <c>Vacaciones_ApiBuk</c> (Capa 3). Idempotente: en modo
    /// completo (escaneo manual) reemplaza TODAS las filas del empleado por el feed histórico; en modo
    /// incremental (cron nocturno) la <paramref name="source"/> ya viene filtrada y solo reescribe las
    /// filas proporcionales/compensadas, conservando el historial regular de escaneos anteriores.
    /// Con <paramref name="saveChanges"/> en falso deja los cambios staging: quien orquesta guarda
    /// una sola vez por empleado.
    /// La conciliación con C1 y la generación del ledger C4 se hacen en fases posteriores sobre esta
    /// capa cruda, sin heurísticas de gemelos.
    /// </summary>
    private async Task<int> UpsertApiPeriodsAsync(
        IbrDbContext db,
        int employeeId,
        IReadOnlyList<BukEarnedVacation> source,
        bool incremental,
        bool saveChanges,
        CancellationToken cancellationToken)
    {
        var existing = await db.PeriodosApiBuk
            .Where(period => period.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);
        if (incremental)
        {
            // El cron solo reescribe la trunca actual; el historial (regular y compensado) no se toca.
            existing = existing.Where(period => period.IsProportional).ToList();
        }
        db.PeriodosApiBuk.RemoveRange(existing);

        var syncedAt = clock.UtcStamp();
        var inserted = 0;
        foreach (var item in source)
        {
            var start = ParseDate(item.PeriodStartDate);
            if (start is null) continue;

            db.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = item.VacationDefinitionId,
                PeriodStartDate = start.Value,
                PeriodEndDate = ParseDate(item.PeriodStartDate) is { } s ? s.AddYears(1).AddDays(-1) : null,
                EarnedDays = item.EarnedDays,
                IsProportional = item.Proportional ?? false,
                EarnedAt = ParseDate(item.EarnedAt),
                Compensated = item.Compensated ?? false,
                ExpirationDate = ParseDate(item.ExpirationDate),
                SyncedAt = syncedAt,
            });
            inserted++;
        }

        if (saveChanges)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        return inserted;
    }

    /// <summary>
    /// Cron: solo se conserva el periodo trunco actual (<c>proportional = true</c>) y nunca uno
    /// anterior a la <c>FechaCorte</c> del Excel limpio publicado. El pasado no se recalcula.
    /// </summary>
    private static List<BukEarnedVacation> FilterCronRows(
        IReadOnlyList<BukEarnedVacation> source,
        DateOnly? cutoff)
    {
        var kept = new List<BukEarnedVacation>();
        foreach (var item in source)
        {
            if (item.Proportional != true) continue;
            if (ParseDate(item.PeriodStartDate) is not { } start) continue;
            if (cutoff is { } corte && start < corte) continue;

            kept.Add(item);
        }

        return kept;
    }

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
        var months = new HashSet<(int Year, int Month)>();
        var pendientes = 0;
        var detectedAt = clock.UtcStamp();

        foreach (var sourceRequest in selected)
        {
            var start = ParseDate(sourceRequest.StartDate);
            var end = ParseDate(sourceRequest.EndDate);
            if (start is null || end is null) continue;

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

        return new RequestUpsertResult(changed, missing, employeeIds, months);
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
            logger.LogDebug(
                "EmployeeID {EmployeeId}: incorporación V2 omitida ({Reason}).",
                employeeId,
                result.Kind);
            return;
        }

        logger.LogInformation(
            "EmployeeID {EmployeeId}: incorporado al Ledger V2 ({Kind}, vínculo {Vinculo}, " +
            "períodos {Periods}, devengos {Movements}).",
            employeeId,
            result.Kind,
            result.VinculoLaboralId,
            result.PeriodsCreated,
            result.MovementsCreated);

        foreach (var warning in result.Warnings)
        {
            logger.LogWarning(
                "EmployeeID {EmployeeId}: incorporación V2 incompleta: {Warning}",
                employeeId,
                warning);
        }
    }

    private void LogTruncasResult(int employeeId, VacationBukTruncasResult result)
    {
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
        IReadOnlyCollection<(int Year, int Month)> Months);

    private readonly record struct BalanceSyncResult(
        int Processed,
        int Updated,
        int Skipped,
        int Failed,
        int OmittedFutureHire = 0,
        string? OmittedFutureHireIds = null,
        IReadOnlyCollection<int>? FailedIds = null);
}

