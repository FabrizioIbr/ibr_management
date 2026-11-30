using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Api.Controllers;

[ApiController]
[Authorize(Policy = PortalPolicies.ControlVacaciones)]
[Route("api/planificacion")]
public sealed class PlanificacionController(
    IVacationTeamService team,
    ICurrentUserAccessor currentUser,
    IDbContextFactory<IbrDbContext> dbContextFactory) : ControllerBase
{
    /// <summary>Matriz de planificación (empleado × próximos 4 meses) del equipo del jefe efectivo.</summary>
    [HttpGet("matriz")]
    public async Task<ActionResult<VacationMatrizDto>> Matriz(CancellationToken cancellationToken)
    {
        var employeeId = await EffectiveIbrEmployeeAsync(cancellationToken);
        if (employeeId is null) return NotFound();

        return Ok(await team.GetMatrizAsync(employeeId.Value, unrestricted: false, cancellationToken: cancellationToken));
    }

    private async Task<int?> EffectiveIbrEmployeeAsync(CancellationToken cancellationToken)
    {
        var effective = await currentUser.ResolveAsync(User, cancellationToken);
        if (effective.EmployeeId is not { } employeeId || employeeId <= 0) return null;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var inIbr = await db.Employees.AsNoTracking()
            .AnyAsync(employee => employee.EmployeeId == employeeId && employee.CompanyId == 2, cancellationToken);

        return inIbr ? employeeId : null;
    }
}
