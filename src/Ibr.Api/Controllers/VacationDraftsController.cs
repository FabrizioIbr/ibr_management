using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ibr.Api.Controllers;

/// <summary>
/// Borradores de asignación de solicitudes. Solo escriben en la tabla de borrador; no crean Goces
/// ni modifican saldos. Lectura y escritura con las políticas de Remuneraciones.
/// </summary>
[ApiController]
[Route("api/vacaciones/borradores")]
public sealed class VacationDraftsController(IVacationDraftService drafts) : ControllerBase
{
    [HttpGet("{employeeId:int}")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<VacationDraftBoardDto>> GetBoard(
        int employeeId,
        CancellationToken cancellationToken) =>
        Ok(await drafts.GetBoardAsync(employeeId, cancellationToken));

    [HttpPut]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<VacationDraftBoardDto>> Save(
        [FromBody] VacationDraftSaveInput input,
        CancellationToken cancellationToken) =>
        Ok(await drafts.SaveAsync(input, cancellationToken));

    [HttpDelete("{employeeId:int}")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<VacationDraftBoardDto>> Clear(
        int employeeId,
        [FromQuery] string autor,
        CancellationToken cancellationToken) =>
        Ok(await drafts.ClearAsync(employeeId, autor, cancellationToken));
}
