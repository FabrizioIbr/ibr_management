using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations.Indicators;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Sincroniza el vínculo entre <c>Planificacion_Vacaciones</c> y las solicitudes de Buk sin
/// sobrescribir la planificación original.
/// <para>
/// Reglas nuevas:
/// <list type="bullet">
///   <item>Una coincidencia exacta y única se asocia automáticamente y persiste <c>SolicitudID</c>.</item>
///   <item>Una coincidencia parcial o ambigua NO cambia fechas: queda para revisión manual.</item>
///   <item>Una solicitud sin ningún plan se registra como plan espejo de Buk (compatibilidad con
///   la matriz histórica) y la pantalla de conciliación la muestra como “sin planificación local”.</item>
///   <item>Un plan local sin solicitud sigue disponible; no se elimina automáticamente.</item>
///   <item>Solo se eliminan los planes espejo creados por este reconciliador y cuya solicitud
///   desapareció de Buk. Los planes originales del jefe nunca se borran aquí.</item>
/// </list>
/// </para>
/// Es idempotente: se puede llamar desde la sincronización, la matriz y el snapshot sin duplicar planes.
/// </summary>
internal static class VacationPlanReconciler
{
    private static readonly string[] ClosedStatuses = ["rejected", "cancelled", "canceled"];

    /// <summary>Planes por transacción: evita sostener un bloqueo de tabla durante toda la pasada.</summary>
    private const int SaveBatchSize = 100;

    /// <summary>Evita que dos pasadas simultáneas (cron + matriz) inserten el mismo plan dos veces.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<PlanReconciliationResult> ReconcileAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        TimeProvider clock,
        CancellationToken cancellationToken = default,
        IPlanningLedgerReader? planningLedgerReader = null)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            return await ReconcileCoreAsync(db, employeeIds, clock, cancellationToken, planningLedgerReader);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<PlanReconciliationResult> ReconcileCoreAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        TimeProvider clock,
        CancellationToken cancellationToken = default,
        IPlanningLedgerReader? planningLedgerReader = null)
    {
        if (employeeIds.Count == 0) return default;

        var ids = employeeIds.Distinct().ToArray();
        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.EmployeeId))
            .Select(employee => new { employee.EmployeeId, BossId = employee.BossIdMap ?? employee.BossId, employee.Email })
            .ToDictionaryAsync(employee => employee.EmployeeId, cancellationToken);

        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => ids.Contains(request.EmployeeId) && request.VacationId > 0)
            .ToListAsync(cancellationToken);

        var plans = await db.VacationPlans
            .Where(plan => ids.Contains(plan.EmployeeId))
            .ToListAsync(cancellationToken);

        if (requests.Count == 0 && plans.Count == 0) return default;

        var activeRequests = requests.Where(IsActive).ToList();
        var deletedRequests = requests.Where(request => request.RequiereAuditoria == true).ToList();
        var activeByKey = activeRequests
            .GroupBy(request => Key(request.EmployeeId, request.StartDate, request.EndDate))
            .ToDictionary(group => group.Key, group => group.ToList());
        var deletedKeys = deletedRequests
            .Select(request => Key(request.EmployeeId, request.StartDate, request.EndDate))
            .ToHashSet();
        var now = clock.UtcStamp();

        // El corte histórico de auto-planificación se conserva para no inventar meses antiguos.
        var today = clock.PeruToday();
        var currentMonthStart = new DateOnly(today.Year, today.Month, 1);
        var autoPlanFrom = currentMonthStart < IndicatorSnapshotService.PrimerMes.FirstDay
            ? currentMonthStart
            : IndicatorSnapshotService.PrimerMes.FirstDay;

        var created = 0;
        var confirmed = 0;
        var deleted = 0;
        var reopened = 0;
        var pendientes = 0;

        async Task SaveBatchAsync()
        {
            if (pendientes < SaveBatchSize) return;
            await db.SaveChangesAsync(cancellationToken);
            pendientes = 0;
        }

        // 1) Limpieza limitada a los espejos creados por el reconciliador. Un plan original del
        //    jefe con la misma solicitud eliminada se conserva y se resuelve en Conciliación.
        foreach (var plan in plans.Where(VacationPlanOrigin.IsAutoGenerated).ToList())
        {
            var key = Key(plan.EmployeeId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta);
            if (!deletedKeys.Contains(key) || activeByKey.ContainsKey(key)) continue;
            if (plan.Estado == VacationPlanStatus.Pendiente && HasLaterPlan(plan, plans)) continue;

            db.VacationPlans.Remove(plan);
            plans.Remove(plan);
            deleted++;
            pendientes++;
            await SaveBatchAsync();
        }

        var plansByKey = plans
            .GroupBy(plan => Key(plan.EmployeeId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta))
            .ToDictionary(group => group.Key, group => group.OrderBy(plan => plan.Id).ToList());
        var plansByEmployee = plans
            .GroupBy(plan => plan.EmployeeId)
            .ToDictionary(group => group.Key, group => group.ToList());

        // 2) Asociación automática SOLO cuando hay una única solicitud y un único plan con las
        //    mismas fechas. Las coincidencias parciales no tocan el plan original.
        foreach (var request in activeRequests
                     .Where(request => request.EndDate >= autoPlanFrom)
                     .OrderBy(request => request.RequestedAt ?? DateTime.MinValue)
                     .ThenBy(request => request.VacationId))
        {
            var key = Key(request.EmployeeId, request.StartDate, request.EndDate);
            activeByKey.TryGetValue(key, out var sameKeyRequests);
            plansByKey.TryGetValue(key, out var exactPlans);
            var exactPlanCount = exactPlans?.Count ?? 0;
            var exactRequestCount = sameKeyRequests?.Count ?? 0;

            if (exactPlanCount == 1 && exactRequestCount == 1)
            {
                var plan = exactPlans![0];
                var changed = false;

                if (plan.SolicitudId != request.VacationId)
                {
                    plan.SolicitudId = request.VacationId;
                    changed = true;
                }

                if (!string.Equals(plan.Estado, VacationPlanStatus.Confirmado, StringComparison.Ordinal))
                {
                    plan.Estado = VacationPlanStatus.Confirmado;
                    changed = true;
                }

                if (changed)
                {
                    plan.UpdatedAt = now;
                    confirmed++;
                    pendientes++;
                    await SaveBatchAsync();
                }

                continue;
            }

            if (exactPlanCount > 0)
            {
                // Dos planes idénticos o dos solicitudes idénticas: no se elige por el usuario.
                continue;
            }

            // Una solicitud sin planificación local: si no hay ningún plan que se cruce, se crea
            // el espejo histórico que la matriz ya mostraba. Si hay cruce, se deja intacto para
            // que Conciliación muestre el descuadre.
            var hasOverlap = plansByEmployee
                .GetValueOrDefault(request.EmployeeId, [])
                .Any(plan => plan.FechaInicioPropuesta <= request.EndDate
                             && plan.FechaFinPropuesta >= request.StartDate);
            if (hasOverlap) continue;

            var employee = employees.GetValueOrDefault(request.EmployeeId);
            var creatorId = request.EmployeeId;
            var creatorEmail = employee?.Email;
            if (employee?.BossId is { } bossId && bossId != request.EmployeeId
                && employees.TryGetValue(bossId, out var manager))
            {
                creatorId = bossId;
                creatorEmail = manager.Email;
            }

            var mirror = new VacationPlan
            {
                EmployeeId = request.EmployeeId,
                FechaInicioPropuesta = request.StartDate,
                FechaFinPropuesta = request.EndDate,
                DiasPropuestos = CalendarDays(request.StartDate, request.EndDate),
                Estado = VacationPlanStatus.Confirmado,
                Origen = VacationPlanOrigin.BukEspejo,
                SolicitudId = request.VacationId,
                Observaciones = $"{VacationPlanOrigin.AutoConciliadoPrefix} - Solicitud #{request.VacationId}",
                CreatedAt = now,
                UpdatedAt = now,
                CreatedByEmployeeId = creatorId,
                CreatedByEmail = creatorEmail
            };

            db.VacationPlans.Add(mirror);
            plans.Add(mirror);
            plansByKey[key] = [mirror];
            plansByEmployee.TryAdd(request.EmployeeId, []);
            plansByEmployee[request.EmployeeId].Add(mirror);
            created++;
            pendientes++;
            await SaveBatchAsync();
        }

        // 3) Vínculos que dejaron de ser válidos. Se limpia SolicitudID y, solo en planes
        //    originales, se reabre el estado. Los espejos de Buk no se reabren para no ofrecerlos
        //    como planificación local.
        foreach (var plan in plans)
        {
            if (plan.SolicitudId is { } solicitudId)
            {
                var linked = requests.FirstOrDefault(request => request.VacationId == solicitudId);
                if (linked is not null && IsActive(linked) && linked.EmployeeId == plan.EmployeeId)
                {
                    continue;
                }

                if (VacationPlanOrigin.IsAutoGenerated(plan) && linked is not null)
                {
                    // El espejo de Buk ya no representa una solicitud vigente y nunca fue un plan
                    // original del jefe: se retira para no dejarlo como plan fantasma.
                    db.VacationPlans.Remove(plan);
                    plans.Remove(plan);
                    deleted++;
                    pendientes++;
                    await SaveBatchAsync();
                    continue;
                }

                plan.SolicitudId = null;
                if (!VacationPlanOrigin.IsAutoGenerated(plan)
                    && string.Equals(plan.Estado, VacationPlanStatus.Confirmado, StringComparison.Ordinal))
                {
                    plan.Estado = VacationPlanStatus.Pendiente;
                    reopened++;
                }

                plan.UpdatedAt = now;
                pendientes++;
                await SaveBatchAsync();
                continue;
            }

            if (VacationPlanOrigin.IsAutoGenerated(plan)) continue;
            if (!string.Equals(plan.Estado, VacationPlanStatus.Confirmado, StringComparison.Ordinal)) continue;

            var key = Key(plan.EmployeeId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta);
            if (activeByKey.ContainsKey(key)) continue;

            plan.Estado = VacationPlanStatus.Pendiente;
            plan.UpdatedAt = now;
            reopened++;
            pendientes++;
            await SaveBatchAsync();
        }

        // 4) Desglose FIFO de las cuatro bolsas (Opción A). Si a un plan le falta el desglose o su
        //    suma no cuadra con DiasPropuestos, se recalcula toda la cadena cronológica del C4.
        var planningLedger = planningLedgerReader is null
            ? new PlanningLedgerSnapshot(
                await db.LedgerFinales.AsNoTracking()
                    .Where(row => ids.Contains(row.EmployeeId))
                    .ToListAsync(cancellationToken),
                new Dictionary<int, decimal>())
            : await planningLedgerReader.LoadAsync(db, ids, clock.PeruToday(), cancellationToken);
        var ledgerByEmployee = planningLedger.Rows
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(
                group => group.Key,
                group => VacationBagFifo.FromLedger(group));

        foreach (var group in plans.GroupBy(plan => plan.EmployeeId))
        {
            if (planningLedger.BlockedEmployees.Contains(group.Key)) continue;

            var cadena = group
                .OrderBy(plan => plan.FechaInicioPropuesta)
                .ThenBy(plan => plan.Id)
                .ToList();

            if (cadena.All(HasDesgloseConsistente)) continue;

            var pool = new VacationBagPool(
                ledgerByEmployee.GetValueOrDefault(group.Key) ?? new VacationBagBalance(0m, 0m, 0m, 0m));
            foreach (var plan in cadena)
            {
                plan.DesgloseBolsas = VacationBagFifo.ToJson(pool.Take(plan.DiasPropuestos));
                pendientes++;
                await SaveBatchAsync();
            }
        }

        if (pendientes > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return new PlanReconciliationResult(created, Adjusted: 0, confirmed, deleted, reopened);
    }

    private static bool IsActive(VacationRequest request) =>
        request.RequiereAuditoria != true
        && !ClosedStatuses.Contains((request.Status ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>El plan ya tiene desglose y sus entradas suman exactamente los días propuestos.</summary>
    private static bool HasDesgloseConsistente(VacationPlan plan) =>
        plan.DesgloseBolsas is not null
        && VacationBagFifo.Parse(plan.DesgloseBolsas).Sum(item => item.Dias) == plan.DiasPropuestos;

    /// <summary>
    /// La planificación es una cadena ordenada por el orden de creación (Id), no por las fechas de
    /// goce. Un plan anterior no puede desaparecer mientras exista otro creado después.
    /// </summary>
    private static bool HasLaterPlan(VacationPlan plan, IReadOnlyCollection<VacationPlan> plans) =>
        plans.Any(candidate => candidate.EmployeeId == plan.EmployeeId
                               && candidate.Id > plan.Id);

    private static decimal CalendarDays(DateOnly start, DateOnly end) =>
        end < start ? 0 : end.DayNumber - start.DayNumber + 1;

    private static (int EmployeeId, DateOnly Start, DateOnly End) Key(int employeeId, DateOnly start, DateOnly end) =>
        (employeeId, start, end);
}

/// <summary>Conteo de ajustes aplicados por <see cref="VacationPlanReconciler"/>.</summary>
internal readonly record struct PlanReconciliationResult(
    int Created,
    int Adjusted,
    int Confirmed,
    int Deleted,
    int Reopened)
{
    public int Total => Created + Adjusted + Confirmed + Deleted + Reopened;
}
