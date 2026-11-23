using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ibr.Api.Controllers;

[ApiController]
[Authorize(Policy = Ibr.Application.Auth.PortalPolicies.Authenticated)]
[Route("api/planificacion")]
public sealed class PlanificacionController(IVacationTeamService team) : ControllerBase
{
    /// <summary>Matriz de planificación (empleado × próximos 4 meses) del equipo del jefe autenticado.</summary>
    [HttpGet("matriz")]
    public async Task<ActionResult<VacationMatrizDto>> Matriz(CancellationToken cancellationToken)
    {
        var employeeId = EmployeeId();
        if (employeeId <= 0) return Ok(new VacationMatrizDto([], []));
        return Ok(await team.GetMatrizAsync(employeeId, unrestricted: false, cancellationToken));
    }

    /// <summary>Empleado efectivo: el suplantado si hay modo Camaleón; si no, el de la cuenta.</summary>
    private int EmployeeId() => User.GetCurrentEmployeeId() ?? 0;
}
