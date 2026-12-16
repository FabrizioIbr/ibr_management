using System.Security.Claims;
using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Ibr.Api.Controllers;

[ApiController]
[Authorize(Policy = PortalPolicies.RemuneracionesAdmin)]
[Route("api/vacaciones/historico")]
public sealed class VacationHistoryReprojectionController(
    IVacationHistoryReprojectionService reprojectionService) : ControllerBase
{
    [HttpPost("reproyectar")]
    [ProducesResponseType<VacationHistoryReprojectionResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<VacationHistoryReprojectionResult>> Reproject(
        [FromBody] VacationHistoryReprojectionRequest request,
        CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.Email)
                    ?? User.FindFirstValue("email")
                    ?? User.FindFirstValue("preferred_username")
                    ?? User.Identity?.Name;
        if (string.IsNullOrWhiteSpace(actor))
            return Forbid();

        try
        {
            var result = await reprojectionService.ReprojectAsync(request.EmployeeIds, actor, cancellationToken);
            return Ok(result);
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new ProblemDetails { Title = "Lista de reproyección inválida", Detail = exception.Message });
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("reproyección focalizada", StringComparison.OrdinalIgnoreCase))
        {
            return Conflict(new ProblemDetails { Title = "Reproyección en curso", Detail = exception.Message });
        }
    }
}
