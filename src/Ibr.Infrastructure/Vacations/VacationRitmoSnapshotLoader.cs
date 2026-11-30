using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Única fuente para S bruto y Existentes. Se usa desde el DataSource y desde
/// VacationTeamService para que ambos calculen exactamente lo mismo.
/// S bruto = RemainingDays + PlanCoveredDays + BukCoveredDays.
/// </summary>
public static class VacationRitmoSnapshotLoader
{
    public static async Task<RitmoSnapshot> LoadAsync(
        IbrDbContext db,
        VacationMatrizRowDto row,
        DateOnly asOf,
        int? excludePlanId,
        CancellationToken cancellationToken = default)
    {
        var existentes = await LoadExistentesAsync(db, row.EmployeeId, asOf, excludePlanId, cancellationToken);
        var sBruto = PlanningCents.FromDays(
            row.RemainingDays + row.PlanCoveredDays + row.BukCoveredDays);
        var existenteCents = existentes.Sum(item =>
            PlanningCents.FromDays(item.Fin.DayNumber - item.Inicio.DayNumber + 1));
        var neto = Math.Max(0, sBruto - existenteCents);

        return new RitmoSnapshot(sBruto, existenteCents, neto, existentes);
    }

    /// <summary>
    /// Planes futuros propios y Buk no aprobadas sin plan. Excluye:
    /// - planes con una Buk aprobada en las mismas fechas (C4 ya la descontó);
    /// - solicitudes aprobadas (el ledger ya las descontó);
    /// - el plan que se está editando.
    /// </summary>
    private static async Task<IReadOnlyList<ExistenteRitmo>> LoadExistentesAsync(
        IbrDbContext db,
        int employeeId,
        DateOnly asOf,
        int? excludePlanId,
        CancellationToken cancellationToken)
    {
        var plans = await db.VacationPlans
            .AsNoTracking()
            .Where(plan => plan.EmployeeId == employeeId
                           && plan.FechaFinPropuesta >= asOf
                           && (plan.Estado == "Pendiente" || plan.Estado == "Confirmado")
                           && (excludePlanId == null || plan.Id != excludePlanId))
            .Select(plan => new
            {
                plan.Id,
                plan.FechaInicioPropuesta,
                plan.FechaFinPropuesta,
                plan.Estado
            })
            .ToListAsync(cancellationToken);

        var buk = await db.VacationRequests
            .AsNoTracking()
            .Where(request => request.EmployeeId == employeeId
                              && request.EndDate >= asOf
                              && request.Status != "rejected"
                              && request.Status != "cancelled"
                              && request.Status != "canceled"
                              && request.RequiereAuditoria != true)
            .Select(request => new
            {
                request.VacationId,
                request.StartDate,
                request.EndDate,
                request.Status
            })
            .ToListAsync(cancellationToken);

        var approvedRanges = buk
            .Where(request => request.Status == "approved")
            .Select(request => (request.StartDate, request.EndDate))
            .ToHashSet();
        var planRanges = plans
            .Select(plan => (plan.FechaInicioPropuesta, plan.FechaFinPropuesta))
            .ToHashSet();

        var existentes = plans
            .Where(plan => !approvedRanges.Contains((plan.FechaInicioPropuesta, plan.FechaFinPropuesta)))
            .Select(plan => new ExistenteRitmo(
                plan.FechaInicioPropuesta,
                plan.FechaFinPropuesta,
                plan.Id,
                plan.Estado,
                EsOficial: true))
            .ToList();

        existentes.AddRange(buk
            .Where(request => request.Status is "submitted" or "pre_approved")
            .Where(request => !planRanges.Contains((request.StartDate, request.EndDate)))
            .Select(request => new ExistenteRitmo(
                request.StartDate,
                request.EndDate,
                request.VacationId,
                "Buk",
                EsOficial: false)));

        return existentes
            .OrderBy(item => item.Inicio)
            .ThenBy(item => item.Fin)
            .ToList();
    }
}
