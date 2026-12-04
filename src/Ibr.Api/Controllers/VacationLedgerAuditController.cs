using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Api.Controllers;

[ApiController]
[Authorize(Policy = PortalPolicies.RemuneracionesRead)]
[Route("api/vacaciones/colaborador")]
public sealed class VacationLedgerAuditController(
    IVacationTeamService team,
    ICurrentUserAccessor currentUser,
    IDbContextFactory<IbrDbContext> dbContextFactory) : ControllerBase
{
    [HttpGet("{employeeId:int}/auditoria-fifo")]
    public async Task<ActionResult<IReadOnlyList<VacationLedgerRowDto>>> Audit(
        int employeeId,
        CancellationToken cancellationToken)
    {
        if (employeeId <= 0) return NotFound();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (!await db.Employees.AsNoTracking().AnyAsync(
                employee => employee.EmployeeId == employeeId && employee.CompanyId == 2,
                cancellationToken)) return NotFound();

        var effective = await currentUser.ResolveAsync(User, cancellationToken);
        if (effective.EmployeeId is not { } bossId || bossId <= 0) return NotFound();

        var summary = await team.GetColaboradorResumenAsync(
            bossId, employeeId, unrestricted: true, cancellationToken, includeAudit: true);
        return summary is null ? NotFound() : Ok(summary.LedgerRows);
    }
}
