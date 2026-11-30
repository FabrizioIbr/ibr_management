using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Carga única de planes y solicitudes para la perspectiva de planificación.
/// No decide cobertura: delega en <see cref="PlanningCoverageBuilder"/>.
/// </summary>
internal static class PlanningCoverageReader
{
    public static async Task<PlanningCoverageResult> LoadAsync(
        IbrDbContext db,
        int employeeId,
        DateOnly asOf,
        decimal targetDays,
        int? excludePlanId = null,
        decimal? officialAvailableDays = null,
        DateOnly? historicalRegularizationStart = null,
        CancellationToken cancellationToken = default)
    {
        var plans = await db.VacationPlans
            .AsNoTracking()
            .Where(plan => plan.EmployeeId == employeeId
                           && plan.FechaFinPropuesta >= asOf
                           && (excludePlanId == null || plan.Id != excludePlanId))
            .Select(plan => new
            {
                plan.Id,
                plan.EmployeeId,
                plan.ConnectId,
                plan.FechaInicioPropuesta,
                plan.FechaFinPropuesta,
                plan.DiasPropuestos,
                plan.Origen,
                plan.Observaciones,
                plan.Estado,
                plan.SolicitudId
            })
            .ToListAsync(cancellationToken);

        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => request.EmployeeId == employeeId && request.VacationId > 0)
            .Select(request => new
            {
                request.VacationId,
                request.EmployeeId,
                request.StartDate,
                request.EndDate,
                request.CalendarDays,
                request.Status,
                request.RequiereAuditoria
            })
            .ToListAsync(cancellationToken);

        var input = new PlanningCoverageInput(
            employeeId,
            asOf,
            targetDays,
            plans.Select(plan => new PlanningCoveragePlanInput(
                plan.Id,
                plan.EmployeeId,
                plan.ConnectId,
                plan.FechaInicioPropuesta,
                plan.FechaFinPropuesta,
                plan.DiasPropuestos,
                ResolveOrigin(plan.Origen, plan.Observaciones),
                plan.Estado,
                plan.SolicitudId,
                null)).ToList(),
            requests.Select(request => new PlanningCoverageRequestInput(
                request.VacationId,
                request.EmployeeId,
                request.StartDate,
                request.EndDate,
                request.CalendarDays,
                request.Status,
                request.RequiereAuditoria == true)).ToList(),
            excludePlanId,
            officialAvailableDays,
            historicalRegularizationStart);

        return PlanningCoverageBuilder.Build(input);
    }

    public static IReadOnlyList<PlanningCoveragePlanInput> MapPlans(IEnumerable<VacationPlan> plans) =>
        plans.Select(plan => new PlanningCoveragePlanInput(
            plan.Id,
            plan.EmployeeId,
            plan.ConnectId,
            plan.FechaInicioPropuesta,
            plan.FechaFinPropuesta,
            plan.DiasPropuestos,
            VacationPlanOrigin.Resolve(plan),
            plan.Estado,
            plan.SolicitudId,
            plan.UpdatedAt)).ToList();

    public static IReadOnlyList<PlanningCoverageRequestInput> MapRequests(IEnumerable<VacationRequest> requests) =>
        requests.Select(request => new PlanningCoverageRequestInput(
            request.VacationId,
            request.EmployeeId,
            request.StartDate,
            request.EndDate,
            request.CalendarDays,
            request.Status,
            request.RequiereAuditoria == true)).ToList();

    private static string ResolveOrigin(string? origin, string? observations)
    {
        if (!string.IsNullOrWhiteSpace(origin)) return origin;
        if (observations?.StartsWith(VacationPlanOrigin.AutoConciliadoPrefix, StringComparison.OrdinalIgnoreCase) == true)
            return VacationPlanOrigin.BukEspejo;
        if (observations?.StartsWith(VacationPlanOrigin.IncorporadoPrefix, StringComparison.OrdinalIgnoreCase) == true)
            return VacationPlanOrigin.BukIncorporado;
        return VacationPlanOrigin.Aprobador;
    }
}
