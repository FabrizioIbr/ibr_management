using Ibr.Application.Buk;
using Ibr.Application.Time;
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
    TimeProvider clock) : IVacationSyncService
{
    /// <summary>Solicitudes por transacción para no bloquear <c>Solicitudes_Vacaciones</c> toda la corrida.</summary>
    private const int SaveBatchSize = 100;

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
        var missing = 0;
        var saldos = 0;
        var ledgerUpdated = 0;
        var processed = 0;
        var failed = new ConcurrentQueue<int>();
        var concurrency = Math.Clamp(options.Value.MaxDegreeOfParallelism, 1, 16);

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
                var availableTask = CaptureAsync(() => bukApiClient.GetAvailableVacationsAsync(connectionId, employeeId, token), token);
                await Task.WhenAll(earnedTask, availableTask);
                var (earned, earnedError) = earnedTask.Result;
                var (available, availableError) = availableTask.Result;

                var stagedPeriods = 0;
                var stagedLedger = false;
                var stagedSaldo = false;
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
                        // Capa 3: los devengos de Buk se espejan en Vacaciones_ApiBuk. En la pasada nocturna
                        // solo se insertan las truncas actuales y las compras sin vencer (optimización del cron);
                        // el historial completo se trae con el escaneo manual por empleado.
                        stagedPeriods = await UpsertApiPeriodsAsync(
                            worker, employeeId, FilterCronRows(earned!, today), incremental: true, saveChanges: false, token);

                        // C4: después de ApiBuk se refrescan Truncas/Compensadas del periodo actual y el
                        // Saldo se recalcula con la fórmula obligatoria.
                        stagedLedger = await ActualizarC4DesdeApiAsync(worker, employeeId, earned!, saveChanges: false, token);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        logger.LogError(exception, "EmployeeID {EmployeeId}: error preparando el espejo ApiBuk/C4.", employeeId);
                        ok = false;
                    }
                }

                // El saldo de Buk (vacations_available) se refresca en la pasada general.
                if (availableError is not null)
                {
                    logger.LogError(availableError, "EmployeeID {EmployeeId}: error refrescando vacations_available.", employeeId);
                    ok = false;
                }
                else if (available?.Vacations is { Count: > 0 } stocks)
                {
                    var employee = await worker.Employees.FirstOrDefaultAsync(candidate => candidate.EmployeeId == employeeId, token);
                    if (employee is not null)
                    {
                        var saldo = stocks.Sum(item => item.Stock);
                        var legales = Stock(stocks, VacationDefinition.TipoLegales);
                        var vencidas = Stock(stocks, VacationDefinition.TipoLegalesVencidas);
                        if (employee.SaldoActualBuk != saldo
                            || employee.SaldoLegalesBuk != legales
                            || employee.SaldoLegalesVencidasBuk != vencidas)
                        {
                            employee.SaldoActualBuk = saldo;
                            employee.SaldoLegalesBuk = legales;
                            employee.SaldoLegalesVencidasBuk = vencidas;
                            stagedSaldo = true;
                        }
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

                if (stagedSaldo) Interlocked.Increment(ref saldos);
                if (stagedLedger) Interlocked.Increment(ref ledgerUpdated);
                Interlocked.Add(ref periods, stagedPeriods);
                if (!ok) failed.Enqueue(employeeId);

                var done = Interlocked.Increment(ref processed);
                if (done % 50 == 0)
                {
                    logger.LogInformation(
                        "Vacaciones: {Processed}/{Total} empleados procesados (periodos: {Periods}, saldos: {Saldos}, fallidos: {Failed}).",
                        done, targetIds.Count, Volatile.Read(ref periods), Volatile.Read(ref saldos), failed.Count);
                }
            });

        try
        {
            var requested = await bukApiClient.GetRequestedVacationsAsync(connectionId, cancellationToken);
            var upsert = await UpsertRequestsAsync(db, requested, localIds, cancellationToken);
            requests = upsert.Changed;
            missing = upsert.Missing;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Error sincronizando Solicitudes_Vacaciones.");
        }

        // Las solicitudes ya están espejadas: los planes se alinean con Buk en esta misma pasada,
        // sin esperar a que alguien abra la matriz. La conciliación es idempotente (mismo código que
        // usa GetMatrizAsync) y se limita a la nómina local de la compañía sincronizada.
        var reconciliation = default(PlanReconciliationResult);
        try
        {
            reconciliation = await VacationPlanReconciler.ReconcileAsync(db, localIds, clock, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Error auto-conciliando Planificacion_Vacaciones tras la sincronización.");
        }

        // Un fallido por empleado queda aislado: se registra, se cuenta y la corrida sigue.
        var failedIds = failed.Count == 0
            ? null
            : string.Join(", ", failed.Take(100)) + (failed.Count > 100 ? $" … (+{failed.Count - 100} más)" : string.Empty);

        logger.LogInformation(
            "Sincronización de vacaciones completada. Objetivo: {Targets} activos. Procesados: {Processed}. Fallidos: {Failed} [{FailedIds}]. Periodos ApiBuk: {Periods}. Solicitudes: {Requests}. Eliminadas: {Missing}. Saldos: {Saldos}. C4 actualizados: {Ledger}. Planes: {Created} creados, {Adjusted} ajustados, {Confirmed} confirmados, {Deleted} eliminados, {Reopened} reabiertos.",
            targetIds.Count, processed, failed.Count, failedIds, periods, requests, missing, saldos, ledgerUpdated,
            reconciliation.Created, reconciliation.Adjusted, reconciliation.Confirmed, reconciliation.Deleted, reconciliation.Reopened);
        return new VacationSyncResult(periods, requests, missing, ledgerUpdated, failed.Count, failedIds);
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

        var periods = await UpsertApiPeriodsAsync(db, employeeId, earned, incremental: false, saveChanges: false, cancellationToken);

        // C4: truncas y compensaciones vigentes de la API al periodo actual + Saldo recalculado.
        var ledgerUpdated = await ActualizarC4DesdeApiAsync(db, employeeId, earned, saveChanges: false, cancellationToken) ? 1 : 0;

        var available = availableTask.Result;
        if (available?.Vacations is { Count: > 0 } stocks)
        {
            employee.SaldoActualBuk = stocks.Sum(item => item.Stock);
            employee.SaldoLegalesBuk = Stock(stocks, VacationDefinition.TipoLegales);
            employee.SaldoLegalesVencidasBuk = Stock(stocks, VacationDefinition.TipoLegalesVencidas);
        }
        await db.SaveChangesAsync(cancellationToken);

        var requested = await bukApiClient.GetRequestedVacationsAsync(connectionId, cancellationToken);
        var upsert = await UpsertRequestsAsync(db, requested, new HashSet<int> { employeeId }, cancellationToken);

        // El escaneo manual también deja los planes alineados con Buk en el mismo instante.
        var reconciliation = await VacationPlanReconciler.ReconcileAsync(db, [employeeId], clock, cancellationToken);

        logger.LogInformation(
            "Sincronización del colaborador {EmployeeId}: periodos ApiBuk {Periods}, saldo {Saldo}, solicitudes {Requests}, C4 {Ledger}, planes ajustados {Reconciled}.",
            employeeId, periods, employee.SaldoActualBuk, upsert.Changed, ledgerUpdated, reconciliation.Total);
        return new VacationSyncResult(periods, upsert.Changed, upsert.Missing, ledgerUpdated);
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
            existing = existing.Where(period => period.IsProportional || period.Compensated).ToList();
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
    /// Optimización del cron sobre <c>earned_vacations</c>: se conservan solo las filas
    /// <c>proportional = true</c> (las Truncas actuales) y las <c>compensated = true</c> cuyo periodo
    /// aún no vence (<c>expiration_date</c> mayor que hoy o nula). El resto del historial no se
    /// reinserta en cada pasada: se trae completo con el escaneo manual por empleado.
    /// </summary>
    private static List<BukEarnedVacation> FilterCronRows(IReadOnlyList<BukEarnedVacation> source, DateOnly today)
    {
        var kept = new List<BukEarnedVacation>();
        foreach (var item in source)
        {
            if (ParseDate(item.PeriodStartDate) is null) continue;

            if (item.Proportional == true)
            {
                kept.Add(item);
                continue;
            }

            if (item.Compensated == true)
            {
                var expiration = ParseDate(item.ExpirationDate);
                if (expiration is null || expiration > today)
                {
                    kept.Add(item);
                }
            }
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
                hayProporcionales = true;
                truncas += item.EarnedDays;
                if (inicioTrunca is null || start > inicioTrunca)
                {
                    inicioTrunca = start;
                }
            }
            else if (item.Compensated == true)
            {
                var expiration = ParseDate(item.ExpirationDate);
                if (expiration is null || expiration > today)
                {
                    hayCompensaciones = true;
                    compensadas += item.EarnedDays;
                }
            }
        }

        if (!hayProporcionales && !hayCompensaciones) return false;

        var legales = await db.LedgerFinales
            .Where(row => row.EmployeeId == employeeId && row.BagType == VacationLedgerCategory.Legales)
            .ToListAsync(cancellationToken);
        if (legales.Count == 0)
        {
            logger.LogWarning(
                "EmployeeID {EmployeeId}: sin filas Legales en Vacaciones_LedgerFinal; no se pudieron refrescar las truncas de la API.",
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

        var changed = false;
        if (hayProporcionales && destino.TruncatedDays != truncas)
        {
            destino.TruncatedDays = truncas;
            changed = true;
        }

        // Compensadas solo se sobreescribe cuando la API reporta una compensación vigente nueva:
        // la fila puede estar gestionada por un Acuerdo_Compra local que Buk aún no compensa.
        if (hayCompensaciones && compensadas > 0m && destino.CompensatedDays != compensadas)
        {
            destino.CompensatedDays = compensadas;
            changed = true;
        }

        if (!changed) return false;

        VacationLedgerBalance.Recalculate(destino);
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

    private async Task<RequestUpsertResult> UpsertRequestsAsync(
        IbrDbContext db,
        IReadOnlyList<BukVacationRequest> source,
        IReadOnlySet<int> localEmployeeIds,
        CancellationToken cancellationToken)
    {
        var filtered = source
            .Where(request => localEmployeeIds.Contains(request.EmployeeId))
            .ToList();
        var presentIds = filtered.Select(request => request.Id).ToHashSet();
        var scopeIds = localEmployeeIds.ToArray();

        var localRequests = await db.VacationRequests
            .Where(request => scopeIds.Contains(request.EmployeeId))
            .ToListAsync(cancellationToken);
        var existing = localRequests.ToDictionary(request => request.VacationId);
        var changed = 0;
        var pendientes = 0;

        foreach (var sourceRequest in filtered)
        {
            var start = ParseDate(sourceRequest.StartDate);
            var end = ParseDate(sourceRequest.EndDate);
            if (start is null || end is null) continue;

            if (!existing.TryGetValue(sourceRequest.Id, out var request))
            {
                request = new VacationRequest { VacationId = sourceRequest.Id };
                db.VacationRequests.Add(request);
            }

            request.EmployeeId = sourceRequest.EmployeeId;
            request.StartDate = start.Value;
            request.EndDate = end.Value;
            request.CalendarDays = sourceRequest.CalendarDays;
            request.WorkingDays = sourceRequest.WorkingDays;
            request.Status = sourceRequest.Status?.Trim() ?? string.Empty;
            request.VacationTypeId = sourceRequest.VacationTypeId;
            if (!string.IsNullOrWhiteSpace(sourceRequest.Type))
            {
                request.VacationTypeCode = sourceRequest.Type.Trim();
            }
            request.RequestedAt = sourceRequest.RequestedAt;
            request.ApprovedAt = sourceRequest.ApprovedAt;

            request.RequiereAuditoria = false;
            request.FechaDeteccionAnulacion = null;
            changed++;

            pendientes++;
            if (pendientes >= SaveBatchSize)
            {
                await db.SaveChangesAsync(cancellationToken);
                pendientes = 0;
            }
        }

        var missing = 0;
        if (source.Count > 0)
        {
            var detectedAt = clock.UtcStamp();
            foreach (var request in localRequests)
            {
                if (presentIds.Contains(request.VacationId) || IsClosedStatus(request.Status)) continue;

                missing++;
                if (request.RequiereAuditoria == true) continue;

                request.RequiereAuditoria = true;
                request.FechaDeteccionAnulacion = detectedAt;

                pendientes++;
                if (pendientes >= SaveBatchSize)
                {
                    await db.SaveChangesAsync(cancellationToken);
                    pendientes = 0;
                }
            }
        }

        if (pendientes > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return new RequestUpsertResult(changed, missing);
    }

    private static bool IsClosedStatus(string? status) =>
        status is not null
        && (status.Equals("rejected", StringComparison.OrdinalIgnoreCase)
            || status.Equals("cancelled", StringComparison.OrdinalIgnoreCase)
            || status.Equals("canceled", StringComparison.OrdinalIgnoreCase));

    private static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParse(value, out var date) ? date : null;

    /// <summary>Stock exacto de una bolsa de <c>vacations_available</c> por su nombre.</summary>
    private static decimal Stock(IReadOnlyList<BukVacationStock> stocks, string name) =>
        stocks.Where(stock => string.Equals(stock.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase))
            .Sum(stock => stock.Stock);

    private readonly record struct RequestUpsertResult(int Changed, int Missing);
}
