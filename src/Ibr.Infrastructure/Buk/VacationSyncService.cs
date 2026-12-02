using Ibr.Application.Buk;
using Ibr.Application.Time;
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
    IIndicatorSnapshotService? snapshots = null) : IVacationSyncService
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
        var concurrency = Math.Clamp(options.Value.MaxDegreeOfParallelism, 1, 16);
        // Ya no existe el lote de Excel publicado: se sincroniza toda la información que devuelve Buk.
        DateOnly? cutoff = null;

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

                        // C4 vigente: actualiza Truncas del periodo actual y recalcula el Saldo.
                        stagedLedger = await ActualizarC4DesdeApiAsync(
                            worker, employeeId, earned!, saveChanges: false, syncCompensations: false, cutoff, token);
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
                    await VacationPeriodRollover.ApplyAsync(
                        worker, employeeId, clock.PeruToday(), clock.UtcStamp(), token);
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
        try
        {
            var requested = await bukApiClient.GetRequestedVacationsAsync(connectionId, cancellationToken);
            var upsert = await UpsertPendingRequestsAsync(db, requested, localIds, cutoff, cancellationToken);
            requests = upsert.Changed;

            // Las solicitudes nuevas se planifican y el motor FIFO les asigna su bolsa.
            if (upsert.EmployeeIds.Count > 0)
            {
                reconciliation = await VacationPlanReconciler.ReconcileAsync(db, upsert.EmployeeIds, clock, cancellationToken);
                await RefreshSnapshotsAsync(upsert.EmployeeIds, upsert.Months, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Error sincronizando solicitudes nuevas y sus planes.");
        }
        // Un fallido por empleado queda aislado: se registra, se cuenta y la corrida sigue.
        var failedIds = failed.Count == 0
            ? null
            : string.Join(", ", failed.Take(100)) + (failed.Count > 100 ? $" … (+{failed.Count - 100} más)" : string.Empty);

        logger.LogInformation(
            "Sincronización de vacaciones completada. Objetivo: {Targets} activos. Procesados: {Processed}. Fallidos: {Failed} [{FailedIds}]. Truncas ApiBuk: {Periods}. Solicitudes nuevas: {Requests}. C4 actualizados: {Ledger}. Planes: {Created} creados, {Adjusted} ajustados, {Confirmed} confirmados, {Deleted} eliminados, {Reopened} reabiertos.",
            targetIds.Count, processed, failed.Count, failedIds, periods, requests, ledgerUpdated,
            reconciliation.Created, reconciliation.Adjusted, reconciliation.Confirmed, reconciliation.Deleted, reconciliation.Reopened);
        return new VacationSyncResult(periods, requests, 0, ledgerUpdated, failed.Count, failedIds);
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
        var ledgerUpdated = await ActualizarC4DesdeApiAsync(
            db, employeeId, earned, saveChanges: false, syncCompensations: true, cutoff: null, cancellationToken) ? 1 : 0;

        await VacationPeriodRollover.ApplyAsync(
            db, employeeId, clock.PeruToday(), clock.UtcStamp(), cancellationToken);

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
        await RefreshSnapshotsAsync([employeeId], upsert.Months, cancellationToken);

        logger.LogInformation(
            "Sincronización del colaborador {EmployeeId}: periodos ApiBuk {Periods}, saldo {Saldo}, solicitudes {Requests}, C4 {Ledger}, planes ajustados {Reconciled}.",
            employeeId, periods, employee.SaldoActualBuk, upsert.Changed, ledgerUpdated, reconciliation.Total);
        return new VacationSyncResult(periods, upsert.Changed, upsert.Missing, ledgerUpdated);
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

    /// <summary>
    /// Cron: trae solo las solicitudes nuevas/pendientes de Buk (<c>submitted</c>, <c>pre_approved</c>)
    /// posteriores al corte. Si una pendiente con plan desaparece de Buk, se marca para auditoría y
    /// se devuelve su empleado para que la conciliación elimine el plan. No toca el histórico cerrado.
    /// </summary>
    private async Task<RequestUpsertResult> UpsertPendingRequestsAsync(
        IbrDbContext db,
        IReadOnlyList<BukVacationRequest> source,
        IReadOnlySet<int> localEmployeeIds,
        DateOnly? cutoff,
        CancellationToken cancellationToken)
    {
        var filtered = source
            .Where(request => localEmployeeIds.Contains(request.EmployeeId))
            .Where(request => IsPendingStatus(request.Status))
            .Where(request => cutoff is not { } corte
                || (ParseDate(request.StartDate) is { } start && start >= corte))
            .ToList();

        if (source.Count == 0) return new RequestUpsertResult(0, 0, [], []);

        var scopeIds = filtered.Select(request => request.EmployeeId).Distinct().ToArray();

        var existing = (await db.VacationRequests
                .Where(request => scopeIds.Contains(request.EmployeeId))
                .ToListAsync(cancellationToken))
            .ToDictionary(request => request.VacationId);

        var changed = 0;
        var employeeIds = new HashSet<int>();
        var months = new HashSet<(int Year, int Month)>();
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
            request.RequestedAt = sourceRequest.RequestedAt;
            request.ApprovedAt = sourceRequest.ApprovedAt;
            request.RequiereAuditoria = false;
            request.FechaDeteccionAnulacion = null;

            employeeIds.Add(request.EmployeeId);
            AddMonths(months, start.Value, end.Value);
            changed++;
            pendientes++;

            if (pendientes >= SaveBatchSize)
            {
                await db.SaveChangesAsync(cancellationToken);
                pendientes = 0;
            }
        }

        if (pendientes > 0) await db.SaveChangesAsync(cancellationToken);

        // Auto-limpieza del plan: si una solicitud pendiente que ya tenía plan desapareció de Buk,
        // se marca para auditoría y se concilia el empleado para que el plan se elimine. No se toca
        // el histórico cerrado ni solicitudes sin plan.
        var presentIds = source
            .Where(request => localEmployeeIds.Contains(request.EmployeeId))
            .Select(request => request.Id)
            .ToHashSet();

        var localPending = await db.VacationRequests
            .Where(request => localEmployeeIds.Contains(request.EmployeeId)
                              && request.VacationId > 0
                              && request.RequiereAuditoria != true
                              && (request.Status == "submitted" || request.Status == "pre_approved"))
            .ToListAsync(cancellationToken);

        if (localPending.Count > 0)
        {
            var plannedKeys = (await db.VacationPlans
                    .Where(plan => localEmployeeIds.Contains(plan.EmployeeId))
                    .Select(plan => new
                    {
                        plan.EmployeeId,
                        plan.FechaInicioPropuesta,
                        plan.FechaFinPropuesta
                    })
                    .ToListAsync(cancellationToken))
                .Select(plan => (plan.EmployeeId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta))
                .ToHashSet();

            var detectedAt = clock.UtcStamp();
            var missing = 0;
            foreach (var request in localPending)
            {
                if (presentIds.Contains(request.VacationId)) continue;
                if (!plannedKeys.Contains((request.EmployeeId, request.StartDate, request.EndDate))) continue;

                request.RequiereAuditoria = true;
                request.FechaDeteccionAnulacion = detectedAt;
                employeeIds.Add(request.EmployeeId);
                AddMonths(months, request.StartDate, request.EndDate);
                missing++;
            }

            if (missing > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            return new RequestUpsertResult(changed, missing, employeeIds, months);
        }

        return new RequestUpsertResult(changed, 0, employeeIds, months);
    }

    private static bool IsPendingStatus(string? status) =>
        status is not null
        && (status.Trim().Equals("submitted", StringComparison.OrdinalIgnoreCase)
            || status.Trim().Equals("pre_approved", StringComparison.OrdinalIgnoreCase));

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
        var employeeIds = new HashSet<int>();
        var months = new HashSet<(int Year, int Month)>();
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
            request.RequestedAt = sourceRequest.RequestedAt;
            request.ApprovedAt = sourceRequest.ApprovedAt;

            request.RequiereAuditoria = false;
            request.FechaDeteccionAnulacion = null;
            employeeIds.Add(request.EmployeeId);
            AddMonths(months, start.Value, end.Value);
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
                employeeIds.Add(request.EmployeeId);
                AddMonths(months, request.StartDate, request.EndDate);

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

        return new RequestUpsertResult(changed, missing, employeeIds, months);
    }

    private static bool IsClosedStatus(string? status) =>
        status is not null
        && (status.Equals("rejected", StringComparison.OrdinalIgnoreCase)
            || status.Equals("cancelled", StringComparison.OrdinalIgnoreCase)
            || status.Equals("canceled", StringComparison.OrdinalIgnoreCase));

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

    /// <summary>Stock exacto de una bolsa de <c>vacations_available</c> por su nombre.</summary>
    private static decimal Stock(IReadOnlyList<BukVacationStock> stocks, string name) =>
        stocks.Where(stock => string.Equals(stock.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase))
            .Sum(stock => stock.Stock);

    private readonly record struct RequestUpsertResult(
        int Changed,
        int Missing,
        IReadOnlyCollection<int> EmployeeIds,
        IReadOnlyCollection<(int Year, int Month)> Months);
}

