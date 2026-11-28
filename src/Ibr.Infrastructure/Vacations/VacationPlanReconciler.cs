using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations.Indicators;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Mantiene <c>Planificacion_Vacaciones</c> alineada con las solicitudes reales de Buk.
/// <para>
/// Reglas:
/// <list type="bullet">
///   <item>Una solicitud vigente sin plan se auto-concilia: se crea el plan con las mismas fechas y
///   estado <c>Confirmado</c>, sin pasar por el estado azul.</item>
///   <item>Si el plan existe pero sus fechas se desviaron, se ajusta a las fechas de Buk: la
///   realidad manda y el jefe no tiene que corregir nada a mano.</item>
///   <item>Si la solicitud asociada fue borrada en Buk (<c>RequiereAuditoria</c>), el plan se elimina.
///   Si el colaborador registra fechas nuevas, la siguiente pasada las auto-planifica en verde.</item>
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
        CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            return await ReconcileCoreAsync(db, employeeIds, clock, cancellationToken);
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
        CancellationToken cancellationToken = default)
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
        var activeKeys = activeRequests.Select(request => Key(request.EmployeeId, request.StartDate, request.EndDate)).ToHashSet();
        var deletedKeys = deletedRequests.Select(request => Key(request.EmployeeId, request.StartDate, request.EndDate)).ToHashSet();
        var now = clock.UtcStamp();

        // No se inventan planes de meses que ya no alimentan la matriz ni el embudo.
        // El corte es el inicio de la serie de indicadores; si el reloj aún está antes
        // (pruebas o despliegue temprano), se usa el inicio del mes actual.
        var today = clock.PeruToday();
        var currentMonthStart = new DateOnly(today.Year, today.Month, 1);
        var autoPlanFrom = currentMonthStart < IndicatorSnapshotService.PrimerMes.FirstDay
            ? currentMonthStart
            : IndicatorSnapshotService.PrimerMes.FirstDay;

        var created = 0;
        var adjusted = 0;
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

        // 1) Auto-limpieza: el plan cuya solicitud exacta ya no existe en Buk se borra.
        //    Solo se conserva si hay otra solicitud vigente con las mismas fechas (pudo re-emitirse).
        //    Tampoco se borra un plan anterior si quedan planes posteriores: la secuencia 7/8 (y el
        //    desglose FIFO) quedaría rota y el primero debe seguir existiendo para poder re-registrar.
        foreach (var plan in plans.ToList())
        {
            var key = Key(plan.EmployeeId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta);
            if (!deletedKeys.Contains(key) || activeKeys.Contains(key)) continue;
            // La secuencia 7/8 solo se protege para planes manuales (Pendiente). Un plan que
            // Buk confirmó y cuya solicitud desapareció debe eliminarse aunque existan planes
            // posteriores: la realidad de Buk manda.
            if (plan.Estado == VacationPlanStatus.Pendiente && HasLaterPlan(plan, plans)) continue;

            db.VacationPlans.Remove(plan);
            plans.Remove(plan);
            deleted++;
            pendientes++;
            await SaveBatchAsync();
        }

        // 2) Auto-conciliación: cada solicitud vigente debe tener un plan exacto en verde.
        var planByExactDates = plans
            .GroupBy(plan => Key(plan.EmployeeId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta))
            .ToDictionary(group => group.Key, group => group.OrderBy(plan => plan.Id).First());
        var plansByEmployee = plans
            .GroupBy(plan => plan.EmployeeId)
            .ToDictionary(group => group.Key, group => group.ToList());

        foreach (var request in activeRequests
                     .Where(request => request.EndDate >= autoPlanFrom)
                     .OrderBy(request => request.RequestedAt ?? DateTime.MinValue)
                     .ThenBy(request => request.VacationId))
        {
            var key = Key(request.EmployeeId, request.StartDate, request.EndDate);
            if (planByExactDates.TryGetValue(key, out var exactPlan))
            {
                if (exactPlan.Estado == VacationPlanStatus.Confirmado) continue;

                exactPlan.Estado = VacationPlanStatus.Confirmado;
                exactPlan.UpdatedAt = now;
                confirmed++;
                pendientes++;
                await SaveBatchAsync();
                continue;
            }

            // El jefe pudo planificar fechas ligeramente distintas. En vez de mostrar una desviación
            // manual, el plan se ajusta a la solicitud real y queda confirmado.
            var overlapping = plansByEmployee
                .GetValueOrDefault(request.EmployeeId, [])
                .Where(plan => plan.FechaInicioPropuesta <= request.EndDate
                               && plan.FechaFinPropuesta >= request.StartDate)
                .OrderBy(plan => plan.Id)
                .FirstOrDefault();

            if (overlapping is not null)
            {
                foreach (var staleKey in planByExactDates
                             .Where(pair => ReferenceEquals(pair.Value, overlapping))
                             .Select(pair => pair.Key)
                             .ToList())
                {
                    planByExactDates.Remove(staleKey);
                }

                overlapping.FechaInicioPropuesta = request.StartDate;
                overlapping.FechaFinPropuesta = request.EndDate;
                overlapping.DiasPropuestos = CalendarDays(request.StartDate, request.EndDate);
                overlapping.Estado = VacationPlanStatus.Confirmado;
                overlapping.UpdatedAt = now;
                planByExactDates[key] = overlapping;
                adjusted++;
                pendientes++;
                await SaveBatchAsync();
                continue;
            }

            var employee = employees.GetValueOrDefault(request.EmployeeId);
            var creatorId = request.EmployeeId;
            var creatorEmail = employee?.Email;
            if (employee?.BossId is { } bossId && bossId != request.EmployeeId
                && employees.TryGetValue(bossId, out var manager))
            {
                creatorId = bossId;
                creatorEmail = manager.Email;
            }

            var plan = new VacationPlan
            {
                EmployeeId = request.EmployeeId,
                FechaInicioPropuesta = request.StartDate,
                FechaFinPropuesta = request.EndDate,
                DiasPropuestos = CalendarDays(request.StartDate, request.EndDate),
                Estado = VacationPlanStatus.Confirmado,
                Observaciones = $"Auto-conciliado desde Buk - Solicitud #{request.VacationId}",
                CreatedAt = now,
                UpdatedAt = now,
                CreatedByEmployeeId = creatorId,
                CreatedByEmail = creatorEmail
            };

            db.VacationPlans.Add(plan);
            plans.Add(plan);
            plansByEmployee.TryAdd(request.EmployeeId, []);
            plansByEmployee[request.EmployeeId].Add(plan);
            planByExactDates[key] = plan;
            created++;
            pendientes++;
            await SaveBatchAsync();
        }

        // 3) Un plan sin solicitud exacta vigente vuelve a azul (pendiente). No se borra: puede ser
        //    un plan legítimo del jefe que el colaborador todavía no registra en Buk.
        foreach (var plan in plans.Where(plan => plan.FechaFinPropuesta >= autoPlanFrom))
        {
            if (plan.Estado != VacationPlanStatus.Confirmado) continue;
            if (activeKeys.Contains(Key(plan.EmployeeId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta))) continue;

            plan.Estado = VacationPlanStatus.Pendiente;
            plan.UpdatedAt = now;
            reopened++;
            pendientes++;
            await SaveBatchAsync();
        }

        // 4) Desglose FIFO de las cuatro bolsas (Opción A). Si a un plan le falta el desglose o su
        //    suma no cuadra con DiasPropuestos (planes antiguos, ajustes de fechas), se recalcula
        //    toda la cadena del colaborador: los planes se reparten el saldo actual del C4 en orden
        //    cronológico Vencida → Acumulada → Disponible → Adelantada. Si todo cuadra, no se toca
        //    nada y la pasada siguiente es barata.
        var ledgerByEmployee = (await db.LedgerFinales
                .AsNoTracking()
                .Where(row => ids.Contains(row.EmployeeId))
                .ToListAsync(cancellationToken))
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(
                group => group.Key,
                group => VacationBagFifo.FromLedger(group));

        foreach (var group in plans.GroupBy(plan => plan.EmployeeId))
        {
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

        return new PlanReconciliationResult(created, adjusted, confirmed, deleted, reopened);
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
