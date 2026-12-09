using Ibr.Application.Vacations.Fractionation;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>Vincula la evidencia del plan con su solicitud sin duplicar consumo efectivo.</summary>
internal static class VacationFractionationAttributionLifecycle
{
    public static async Task<bool> CopyPlanToRequestAsync(
        IbrDbContext db,
        VacationPlan plan,
        VacationRequest request,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        if (plan.EmployeeId != request.EmployeeId
            || plan.FechaInicioPropuesta != request.StartDate
            || plan.FechaFinPropuesta != request.EndDate
            || plan.DiasPropuestos != request.CalendarDays)
            return false;
        if (request.RequiereAuditoria == true
            || !string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase))
            return true;

        var source = await db.VacationFractionationAttributions
            .Where(row => row.EmployeeId == plan.EmployeeId
                          && row.OriginType == VacationFractionationOriginType.Plan
                          && row.OriginId == plan.Id)
            .ToListAsync(cancellationToken);
        if (source.Count == 0 || Math.Abs(source.Sum(row => row.Days) - request.CalendarDays) > 0.00005m)
            return source.Count == 0;

        var target = await db.VacationFractionationAttributions
            .Where(row => row.EmployeeId == request.EmployeeId
                          && row.OriginType == VacationFractionationOriginType.Request
                          && row.OriginId == request.VacationId)
            .ToListAsync(cancellationToken);
        if (target.Count > 0)
        {
            return target.Count == source.Count && source.All(sourceRow => target.Any(targetRow =>
                targetRow.VinculoLaboralId == sourceRow.VinculoLaboralId
                && targetRow.EarningPeriodId == sourceRow.EarningPeriodId
                && targetRow.Block == sourceRow.Block
                && targetRow.Days == sourceRow.Days));
        }

        db.VacationFractionationAttributions.AddRange(source.Select(row => new VacationFractionationAttributionRecord
        {
            EmployeeId = request.EmployeeId,
            VinculoLaboralId = row.VinculoLaboralId,
            EarningPeriodId = row.EarningPeriodId,
            OriginType = VacationFractionationOriginType.Request,
            OriginId = request.VacationId,
            Block = row.Block,
            Days = row.Days,
            Attribution = row.Attribution,
            EvidenceJson = row.EvidenceJson,
            CreatedAt = utcNow,
            CreatedByEmployeeId = row.CreatedByEmployeeId,
            CreatedByEmail = row.CreatedByEmail
        }));
        return true;
    }
}
