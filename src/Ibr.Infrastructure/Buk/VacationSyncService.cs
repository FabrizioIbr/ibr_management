using Ibr.Application.Buk;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;

namespace Ibr.Infrastructure.Buk;

internal sealed class VacationSyncService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IBukApiClient bukApiClient,
    IOptions<BukOptions> options,
    ILogger<VacationSyncService> logger,
    TimeProvider clock,
    IIndicatorSnapshotService? snapshots = null,
    IOptions<VacationLedgerV2Options>? ledgerV2 = null,
    IVacationMovementService? movementService = null,
    IOptions<VacationBukLedgerOptions>? bukLedger = null,
    IVacationBukLedgerPostingService? bukPosting = null) : IVacationSyncService
{
    /// <summary>Solicitudes por transacción para no bloquear <c>Solicitudes_Vacaciones</c> toda la corrida.</summary>
    private const int SaveBatchSize = 100;

    /// <summary>Marca del movimiento de truncas creado por la sincronización de ApiBuk.</summary>
    private const string TruncasApiReason = "Truncas API";
    private const string TruncasApiActor = "API Buk";

    public async Task<VacationSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        try
        {
            await UpsertDefinitionsAsync(db, connectionId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Error sincronizando el catálogo de definiciones de vacaciones.");
        }

        var localIds = (await db.Employees
                .Where(employee => employee.CompanyId == options.Value.CompanyId)
                .Select(employee => employee.EmployeeId)
                .ToListAsync(cancellationToken))
            .ToHashSet();

        // La lista a refrescar viene de Buk (employees/active), no de la tabla local:
        // solo se sincronizan los activos que ya existen en Empleados (la FK lo exige).
        var targetIds = await ResolveActiveEmployeesAsync(connectionId, localIds, cancellationToken);
        var today = clock.PeruToday();

        var periods = 0;
        var requests = 0;
        var ledgerUpdated = 0;
        var processed = 0;
        var failed = new ConcurrentQueue<int>();
        var projectionIds = new ConcurrentDictionary<int, byte>();
        var concurrency = Math.Clamp(options.Value.MaxDegreeOfParallelism, 1, 16);
        // Ya no existe el lote de Excel publicado: se sincroniza toda la información que devuelve Buk.
        DateOnly? cutoff = null;
        var ledgerV2Enabled = ledgerV2?.Value.OfficialEnabled == true;
        var closeService = ledgerV2Enabled
            ? movementService ?? new VacationMovementService(
                dbContextFactory, VacationSystemWriteGuard.Instance, clock)
            : null;

        logger.LogInformation(
            "Vacaciones: refrescando {Count} empleados activos de Buk (concurrencia {Concurrency}).",
            targetIds.Count, concurrency);

        // Un DbContext por empleado (DbContext no es thread-safe); las dos lecturas de Buk del mismo
        // empleado salen en paralelo y TODO lo de ese empleado se persiste en UN solo SaveChanges.
        // El ritmo entre llamadas lo pone el token bucket del pipeline, no un Sleep fijo.
        await Parallel.ForEachAsync(
            targetIds,
            new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = cancellationToken },
            async (employeeId, token) =>
            {
                await using var worker = await dbContextFactory.CreateDbContextAsync(token);

                var earnedTask = CaptureAsync(async () => (IReadOnlyList<BukEarnedVacation>?)await bukApiClient.GetEarnedVacationsAsync(connectionId, employeeId, token), token);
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
                        // Cron: solo el periodo trunco actual posterior al corte del Excel limpio.
                        stagedPeriods = await UpsertApiPeriodsAsync(
                            worker, employeeId, FilterCronRows(earned!, cutoff), incremental: true, saveChanges: false, token);

                        if (ledgerV2Enabled)
                        {
                            var onboardingEvidence = earned!;
                            var onboarding = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                                worker, closeService!, employeeId, onboardingEvidence,
                                today, clock.UtcStamp(), token);
                            LogOnboardingResult(employeeId, onboarding);

                            var close = await VacationPeriodCloseV2.ApplyAsync(
                                worker, closeService!, employeeId, today, clock.UtcStamp(), token);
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
                                    worker, closeService!, employeeId, onboardingEvidence,
                                    today, token);
                                LogTruncasResult(employeeId, truncas);
                                v2Changed |= truncas.Posted;
                            }

                            if (v2Changed) projectionIds.TryAdd(employeeId, 0);
                        }

                        // C4 vigente: actualiza Truncas del periodo actual y recalcula el Saldo.
                        stagedLedger = await ActualizarC4DesdeApiAsync(
                            worker, employeeId, earned!, saveChanges: false, syncCompensations: false, cutoff, token);
                        if (ledgerV2Enabled && stagedLedger) projectionIds.TryAdd(employeeId, 0);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        logger.LogError(exception, "EmployeeID {EmployeeId}: error preparando el espejo ApiBuk/C4.", employeeId);
                        ok = false;
                    }
                }

                // El aniversario se procesa después de refrescar las truncas de ApiBuk: así el
                // cierre convierte el valor más reciente y no uno desactualizado.
                try
                {
                    if (!ledgerV2Enabled)
                    {
                        await VacationPeriodRollover.ApplyAsync(
                            worker, employeeId, clock.PeruToday(), clock.UtcStamp(), token);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "EmployeeID {EmployeeId}: error cerrando el periodo por aniversario.", employeeId);
                    ok = false;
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

        var reconciliation = default(PlanReconciliationResult);
        var changedRequestEmployeeIds = new HashSet<int>();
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
                cutoff,
                today,
                relevanceFrom,
                verifyMissingAgainstBuk: true,
                cancellationToken);
            requests = upsert.Changed;
            changedRequestEmployeeIds.UnionWith(upsert.EmployeeIds);

            // Las solicitudes nuevas se planifican y el motor FIFO les asigna su bolsa.
            if (upsert.EmployeeIds.Count > 0)
                reconciliation = await VacationPlanReconciler.ReconcileAsync(db, upsert.EmployeeIds, clock, cancellationToken);

            // El posting revisa todo el universo pendiente: así clasifica también las
            // solicitudes que ya estaban en la base antes de habilitar esta integración.
            var postingEmployeeIds = ledgerV2Enabled
                ? await ProcessAllBukPostingAsync(cancellationToken)
                : [];

            var projectionTargets = projectionIds.Keys
                .Concat(upsert.EmployeeIds)
                .Concat(postingEmployeeIds)
                .Distinct()
                .ToList();
            if (ledgerV2Enabled && projectionTargets.Count > 0)
            {
                await VacationOfficialLedgerProjection.SynchronizeAsync(
                    db, projectionTargets, today, clock, cancellationToken);
            }

            if (projectionTargets.Count > 0)
                await RefreshSnapshotsAsync(projectionTargets, upsert.Months, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Error sincronizando solicitudes nuevas y sus planes.");
        }

        // Saldos Buk: la primera pasada del día (03:00) cubre toda la nómina; las pasadas
        // posteriores (12:00/17:00) solo los empleados con solicitudes modificadas o saldos
        // pendientes de sincronizar.
        var balances = new BalanceSyncResult(0, 0, 0, 0);
        try
        {
            balances = await SyncBalancesAsync(
                db,
                connectionId,
                targetIds,
                changedRequestEmployeeIds,
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Error sincronizando saldos Buk de vacaciones.");
        }

        // Un fallido por empleado queda aislado: se registra, se cuenta y la corrida sigue.
        var failedIds = failed.Count == 0
            ? null
            : string.Join(", ", failed.Take(100)) + (failed.Count > 100 ? $" … (+{failed.Count - 100} más)" : string.Empty);

        logger.LogInformation(
            "Sincronización de vacaciones completada. Objetivo: {Targets} activos. Procesados: {Processed}. Fallidos: {Failed} [{FailedIds}]. Truncas ApiBuk: {Periods}. Solicitudes nuevas: {Requests}. C4 actualizados: {Ledger}. Planes: {Created} creados, {Adjusted} ajustados, {Confirmed} confirmados, {Deleted} eliminados, {Reopened} reabiertos. Saldos Buk: {BalancesProcessed} procesados, {BalancesUpdated} actualizados, {BalancesSkipped} omitidos, {BalancesFailed} fallidos, {BalancesOmitted} omitidos por ingreso futuro.",
            targetIds.Count, processed, failed.Count, failedIds, periods, requests, ledgerUpdated,
            reconciliation.Created, reconciliation.Adjusted, reconciliation.Confirmed, reconciliation.Deleted, reconciliation.Reopened,
            balances.Processed, balances.Updated, balances.Skipped, balances.Failed, balances.OmittedFutureHire);
        return new VacationSyncResult(
            periods, requests, 0, ledgerUpdated, failed.Count, failedIds,
            balances.Processed, balances.Updated, balances.Skipped, balances.Failed,
            balances.OmittedFutureHire, balances.OmittedFutureHireIds);
    }

    /// <summary>
    /// Ids a refrescar: los empleados activos que reporta Buk (employees/active) y que ya están
    /// registrados localmente. Si el listado falla o viene vacío, se usa la nómina local.
    /// </summary>
    private async Task<List<int>> ResolveActiveEmployeesAsync(int connectionId, IReadOnlySet<int> localIds, CancellationToken cancellationToken)
    {
        try
        {
            var active = await bukApiClient.GetEmployeesAsync(connectionId, cancellationToken);
            var targets = active.Select(employee => employee.Id).Where(localIds.Contains).Distinct().ToList();
            if (targets.Count > 0) return targets;

            logger.LogWarning("Buk devolvió 0 empleados activos en employees/active; se refrescará la nómina local ({Count}).", localIds.Count);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "No se pudo listar employees/active; se usará la nómina local para la sincronización de vacaciones.");
        }

        return [.. localIds];
    }

    public async Task<VacationSyncResult> SyncEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employee = await db.Employees.FirstOrDefaultAsync(candidate => candidate.EmployeeId == employeeId, cancellationToken)
            ?? throw new InvalidOperationException($"No existe el colaborador #{employeeId}; no es un Id de Buk conocido por esta conexión.");

        try
        {
            await UpsertDefinitionsAsync(db, connectionId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "No se pudo refrescar el catálogo de definiciones para el colaborador {EmployeeId}.", employeeId);
        }

        // Escaneo manual (Remuneraciones): SE TRAE TODO EL HISTÓRICO de earned_vacations sin la
        // optimización del cron; es el camino para conciliar de fondo un caso con discrepancias.
        // Las dos lecturas de Buk son independientes: salen en paralelo y todo se guarda UNA vez.
        var earnedTask = bukApiClient.GetEarnedVacationsAsync(connectionId, employeeId, cancellationToken);
        var availableTask = bukApiClient.GetAvailableVacationsAsync(connectionId, employeeId, cancellationToken);
        await Task.WhenAll(earnedTask, availableTask);
        var earned = earnedTask.Result;
        var today = clock.PeruToday();
        var ledgerV2Enabled = ledgerV2?.Value.OfficialEnabled == true;
        var closeService = ledgerV2Enabled
            ? movementService ?? new VacationMovementService(
                dbContextFactory, VacationSystemWriteGuard.Instance, clock)
            : null;

        var periods = await UpsertApiPeriodsAsync(db, employeeId, earned, incremental: false, saveChanges: false, cancellationToken);

        if (ledgerV2Enabled)
        {
            var onboardingEvidence = earned;
            var onboarding = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                db, closeService!, employeeId, onboardingEvidence,
                today, clock.UtcStamp(), cancellationToken);
            LogOnboardingResult(employeeId, onboarding);

            var close = await VacationPeriodCloseV2.ApplyAsync(
                db, closeService!, employeeId, today, clock.UtcStamp(), cancellationToken);
            LogCloseResult(employeeId, close);
            earned = ExcludeClosedProportional(onboardingEvidence, close.ClosedPeriods);

            if (!onboarding.Onboarded && onboarding.Kind == "Ingreso futuro")
            {
                earned = [];
            }
            else
            {
                var truncas = await VacationBukTruncasPosting.ApplyAsync(
                    db, closeService!, employeeId, onboardingEvidence, today, cancellationToken);
                LogTruncasResult(employeeId, truncas);
            }
        }

        // C4: truncas y compensaciones vigentes de la API al periodo actual + Saldo recalculado.
        var ledgerUpdated = await ActualizarC4DesdeApiAsync(
            db, employeeId, earned, saveChanges: false, syncCompensations: true, cutoff: null, cancellationToken) ? 1 : 0;

        if (!ledgerV2Enabled)
        {
            await VacationPeriodRollover.ApplyAsync(
                db, employeeId, clock.PeruToday(), clock.UtcStamp(), cancellationToken);
        }

        var available = availableTask.Result;
        var balanceApplied = TryMapBalances(available, out var saldoActual, out var saldoLegales, out var saldoVencidas);
        if (balanceApplied)
        {
            employee.SaldoActualBuk = saldoActual;
            employee.SaldoLegalesBuk = saldoLegales;
            employee.SaldoLegalesVencidasBuk = saldoVencidas;
            employee.SaldosBukSyncAt = clock.UtcStamp();
        }
        else if (available is not null)
        {
            logger.LogWarning(
                "EmployeeID {EmployeeId}: vacations_available sin bolsas; se conserva el saldo previo.",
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
        if (ledgerV2Enabled)
        {
            await ProcessBukPostingAsync([employeeId], cancellationToken);
            await VacationOfficialLedgerProjection.SynchronizeAsync(
                db, [employeeId], today, clock, cancellationToken);
        }
        await RefreshSnapshotsAsync([employeeId], upsert.Months, cancellationToken);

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
            BalancesSkipped: balanceApplied ? 0 : 1);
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
        IReadOnlySet<int> changedEmployeeIds,
        CancellationToken cancellationToken)
    {
        if (targetIds.Count == 0) return new BalanceSyncResult(0, 0, 0, 0);

        var targets = targetIds.ToHashSet();
        var today = clock.PeruToday();
        var dayStartUtc = DayStartUtc(today);
        var states = await db.Employees
            .AsNoTracking()
            .Where(employee => targets.Contains(employee.EmployeeId))
            .Select(employee => new { employee.EmployeeId, employee.SaldosBukSyncAt, employee.HireDate })
            .ToListAsync(cancellationToken);

        // Ingresos futuros: todavía no tienen saldo que sincronizar. Se excluyen de la nómina
        // elegible y se registran como omitidos por elegibilidad (no como fallidos). Como la
        // comparación usa la fecha de Lima de cada corrida, entran solos el día de su ingreso.
        var futureHireIds = states
            .Where(state => state.HireDate is { } hireDate && hireDate > today)
            .Select(state => state.EmployeeId)
            .ToHashSet();
        var eligibleTargets = targets.Where(employeeId => !futureHireIds.Contains(employeeId)).ToHashSet();

        var pending = states
            .Where(state => !futureHireIds.Contains(state.EmployeeId))
            .Where(state => state.SaldosBukSyncAt is null || state.SaldosBukSyncAt < dayStartUtc)
            .Select(state => state.EmployeeId);

        // La corrida de la mañana es completa por definición, aunque un escaneo manual anterior
        // haya actualizado uno o más empleados. Las corridas de 12:00/17:00 son incrementales.
        var isMorningFullPass = clock.PeruNow().Hour < 12;
        var balanceTargets = isMorningFullPass ? eligibleTargets : pending.ToHashSet();
        if (!isMorningFullPass)
        {
            foreach (var employeeId in changedEmployeeIds)
            {
                if (eligibleTargets.Contains(employeeId)) balanceTargets.Add(employeeId);
            }
        }

        var skipped = eligibleTargets.Count - balanceTargets.Count;
        var processed = 0;
        var updated = 0;
        var failed = 0;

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
                            return;
                        }

                        var available = await bukApiClient.GetAvailableVacationsAsync(connectionId, employeeId, token);
                        if (!TryMapBalances(available, out var saldoActual, out var saldoLegales, out var saldoVencidas))
                        {
                            logger.LogWarning(
                                "EmployeeID {EmployeeId}: vacations_available vacío o inválido; se conserva el saldo previo y queda pendiente.",
                                employeeId);
                            Interlocked.Increment(ref failed);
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
                    }
                });
        }

        var omittedIds = futureHireIds.Count == 0
            ? null
            : string.Join(", ", futureHireIds.Take(100))
                + (futureHireIds.Count > 100 ? $" … (+{futureHireIds.Count - 100} más)" : string.Empty);

        logger.LogInformation(
            "Saldos Buk: nómina elegible {Eligible}, procesados {Processed}, actualizados {Updated}, omitidos {Skipped}, omitidos por ingreso futuro {OmittedFuture}, fallidos {Failed}.",
            eligibleTargets.Count, processed, updated, skipped, futureHireIds.Count, failed);

        return new BalanceSyncResult(processed, updated, skipped, failed, futureHireIds.Count, omittedIds);
    }

    /// <summary>
    /// Refresca solo los snapshots de los empleados cuyas solicitudes cambiaron y solo los meses
    /// afectados (+ mes actual). Nunca hace un barrido masivo ni reescribe meses cerrados.
    /// </summary>
    private async Task RefreshSnapshotsAsync(
        IReadOnlyCollection<int> employeeIds,
        IReadOnlyCollection<(int Year, int Month)> months,
        CancellationToken cancellationToken)
    {
        if (snapshots is null || employeeIds.Count == 0) return;

        var today = clock.PeruToday();
        var targets = months
            .Append((today.Year, today.Month))
            .Distinct()
            .ToList();

        // Los vencimientos del ledger pueden estar en un mes distinto al de la solicitud; también
        // son snapshots afectados porque el «Necesario» de ese mes puede cambiar.
        var ids = employeeIds.ToArray();
        await using (var ledgerDb = await dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            var expirations = await ledgerDb.LedgerFinales.AsNoTracking()
                .Where(row => ids.Contains(row.EmployeeId) && row.IsCurrent && row.MaxUseDate != null)
                .Select(row => row.MaxUseDate!.Value)
                .ToListAsync(cancellationToken);
            foreach (var expiration in expirations)
            {
                var month = (expiration.Year, expiration.Month);
                if (!targets.Contains(month)) targets.Add(month);
            }
        }

        foreach (var employeeId in employeeIds.Distinct())
        {
            foreach (var (year, month) in targets)
            {
                try
                {
                    await snapshots.RecalcularEmpleadoAsync(
                        employeeId, year, month, cancellationToken, overwriteClosed: false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception,
                        "No se pudo refrescar el snapshot de vacaciones del empleado {EmployeeId} para {Anio}-{Mes} tras el sync de Buk.",
                        employeeId, year, month);
                }
            }
        }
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

    /// <summary>
    /// Actualización automática de C4 tras sincronizar ApiBuk: en la fila <c>Legales</c> del periodo
    /// actual se fijan <c>Truncas</c> (devengos proporcionales de la API) y <c>Compensadas</c> (si hubo
    /// una compensación vigente nueva), y el <c>Saldo</c> se recalcula SIEMPRE con la fórmula
    /// (Ganadas − Tomadas − Compensadas − Vencidas) + Truncas (Adelantadas no se resta: duplica a
    /// Tomadas). Con <paramref name="saveChanges"/> en falso deja la fila en staging: el llamado
    /// guarda una sola vez por empleado.
    /// </summary>
    private async Task<bool> ActualizarC4DesdeApiAsync(
        IbrDbContext db,
        int employeeId,
        IReadOnlyList<BukEarnedVacation> earned,
        bool saveChanges,
        bool syncCompensations,
        DateOnly? cutoff,
        CancellationToken cancellationToken)
    {
        var today = clock.PeruToday();
        var truncas = 0m;
        var compensadas = 0m;
        DateOnly? inicioTrunca = null;
        var hayProporcionales = false;
        var hayCompensaciones = false;

        foreach (var item in earned)
        {
            var start = ParseDate(item.PeriodStartDate);
            if (start is null) continue;

            if (item.Proportional == true)
            {
                // El cron nunca recalcula truncas anteriores a la FechaCorte del Excel limpio.
                if (cutoff is { } corte && start < corte) continue;

                hayProporcionales = true;
                truncas += item.EarnedDays;
                if (inicioTrunca is null || start > inicioTrunca)
                {
                    inicioTrunca = start;
                }
            }
            else if (syncCompensations && item.Compensated == true)
            {
                var expiration = ParseDate(item.ExpirationDate);
                if (expiration is null || expiration > today)
                {
                    hayCompensaciones = true;
                    compensadas += item.EarnedDays;
                }
            }
        }

        // Si el periodo ya se cerró por aniversario, sus truncas ya son ganadas. ApiBuk puede
        // seguir reportando la trunca antigua; no se debe volver a escribir.
        if (inicioTrunca is { } inicioCerrado)
        {
            var finCerrado = inicioCerrado.AddYears(1).AddDays(-1);
            var etiquetaCerrada = $"{inicioCerrado.Year}-{finCerrado.Year}";
            var periodoCerrado = await db.VacationMovements
                .AsNoTracking()
                .AnyAsync(movement => movement.EmployeeId == employeeId
                                      && movement.Period == etiquetaCerrada
                                      && movement.Type == VacationMovementType.Devengo
                                      && movement.ReferenceType == VacationMovementReference.Cierre
                                      && movement.Reason == "Cierre por aniversario"
                                      && movement.State == VacationMovementState.Vigente,
                    cancellationToken);
            if (periodoCerrado)
            {
                hayProporcionales = false;
                truncas = 0m;
                inicioTrunca = null;
            }
        }

        if (!hayProporcionales && !hayCompensaciones) return false;

        var legales = await db.LedgerFinales
            .Where(row => row.EmployeeId == employeeId
                && row.BagType == VacationLedgerCategory.Legales
                && row.IsCurrent)
            .ToListAsync(cancellationToken);

        // El aniversario puede estrenar un periodo que C4 todavía no tiene. Se crea la fila
        // estructural para que las primeras truncas de ApiBuk tengan dónde escribirse.
        if (inicioTrunca is { } inicioNuevo)
        {
            var finNuevo = inicioNuevo.AddYears(1).AddDays(-1);
            var etiqueta = $"{inicioNuevo.Year}-{finNuevo.Year}";
            var nueva = legales.FirstOrDefault(row =>
                row.Period == etiqueta || row.PeriodStartDate == inicioNuevo);
            if (nueva is null)
            {
                nueva = new VacationLedgerFinal
                {
                    EmployeeId = employeeId,
                    Period = etiqueta,
                    PeriodStartDate = inicioNuevo,
                    PeriodEndDate = finNuevo,
                    MaxUseDate = finNuevo.AddYears(1),
                    BagType = VacationLedgerCategory.Legales,
                    IsCurrent = true,
                    CalculatedAt = clock.UtcStamp(),
                };
                db.LedgerFinales.Add(nueva);
                legales.Add(nueva);
            }
            else
            {
                nueva.PeriodStartDate ??= inicioNuevo;
                nueva.PeriodEndDate ??= finNuevo;
            }

            VacationLedgerDates.EnsureMaxUseDate(nueva);
        }

        if (legales.Count == 0)
        {
            logger.LogWarning(
                "EmployeeID {EmployeeId}: sin filas Legales vigentes en Vacaciones_LedgerFinal; no se pudieron refrescar las truncas de la API.",
                employeeId);
            return false;
        }

        // Fila destino: el periodo al que pertenece la trunca; si C4 no lo tiene, la bolsa en curso
        // (inicio <= hoy) y, a falta de esa, la más reciente (criterio del consolidador final).
        var destino = (inicioTrunca is { } inicio ? legales.FirstOrDefault(row => row.PeriodStartDate == inicio) : null)
            ?? legales
                .Where(row => row.PeriodStartDate is { } fecha && fecha <= today)
                .OrderByDescending(row => row.PeriodStartDate)
                .FirstOrDefault()
            ?? legales.OrderByDescending(row => row.PeriodStartDate).First();

        // Regla dura: nada anterior al corte publicado se modifica desde el cron.
        if (cutoff is { } cortePublicado
            && destino.PeriodStartDate is { } inicioDestino
            && inicioDestino < cortePublicado)
        {
            logger.LogInformation(
                "EmployeeID {EmployeeId}: se ignora el periodo {Periodo} porque es anterior al corte {Cutoff}.",
                employeeId, destino.Period, cortePublicado.ToString("yyyy-MM-dd"));
            return false;
        }

        var changed = false;
        if (hayProporcionales && destino.TruncatedDays != truncas)
        {
            destino.TruncatedDays = truncas;
            changed = true;
        }

        // Compensadas solo en el escaneo manual: en el cron las gestiona el asistente de importación.
        if (hayCompensaciones && compensadas > 0m && destino.CompensatedDays != compensadas)
        {
            destino.CompensatedDays = compensadas;
            changed = true;
        }

        if (!changed) return false;

        // Con el Ledger V2 oficial activo, el saldo lo manda el libro de movimientos.
        // El cron solo mantiene Truncas/Compensadas como evidencia y no recalcula el pendiente
        // para no pisar los saldos de la apertura promovida.
        if (ledgerV2?.Value.OfficialEnabled != true)
        {
            VacationLedgerBalance.Recalculate(destino);
        }

        destino.CalculatedAt = clock.UtcStamp();
        if (saveChanges)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        logger.LogInformation(
            "C4 del colaborador {EmployeeId} ({Periodo}): Truncas {Truncas}, Compensadas {Compensadas}, Saldo recalculado {Saldo}.",
            employeeId, destino.Period, destino.TruncatedDays, destino.CompensatedDays, destino.PendingBalance);
        return true;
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
    /// valores originales de Buk (incluidos negativos). Una respuesta sin bolsas no se considera
    /// un cero válido: devuelve false y quien llama mantiene el saldo previo.
    /// </summary>
    private static bool TryMapBalances(
        BukVacationsAvailable? available,
        out decimal saldoActual,
        out decimal saldoLegales,
        out decimal saldoVencidas)
    {
        saldoActual = 0m;
        saldoLegales = 0m;
        saldoVencidas = 0m;

        var stocks = available?.Vacations;
        if (stocks is null || stocks.Count == 0) return false;

        saldoActual = stocks.Sum(stock => stock.Stock);
        saldoLegales = Stock(stocks, VacationDefinition.TipoLegales);
        saldoVencidas = Stock(stocks, VacationDefinition.TipoLegalesVencidas);
        return true;
    }

    /// <summary>Inicio del día calendario de Lima expresado en UTC.</summary>
    private static DateTime DayStartUtc(DateOnly peruDate)
    {
        var localMidnight = peruDate.ToDateTime(TimeOnly.MinValue);
        return TimeZoneInfo.ConvertTimeToUtc(localMidnight, PeruTime.Zone);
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
        string? OmittedFutureHireIds = null);
}

