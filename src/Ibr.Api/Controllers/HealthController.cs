using Ibr.Application.Auth;
using Ibr.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Api.Controllers;

/// <summary>
/// Sondas separadas: <c>live</c> es anónima y mínima (no toca la BD ni expone errores);
/// <c>ready</c> exige sesión y comprueba la base. <c>/health</c> se mantiene como alias de live.
/// </summary>
[ApiController]
[Route("health")]
public sealed class HealthController(IbrDbContext db) : ControllerBase
{
    [HttpGet]
    [HttpGet("live")]
    [AllowAnonymous]
    public IActionResult Live() => Ok(new { status = "ok" });

    [HttpGet("ready")]
    [Authorize(Policy = PortalPolicies.Authenticated)]
    public async Task<IActionResult> Ready(CancellationToken cancellationToken)
    {
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken);
            return Ok(new { status = "ok" });
        }
        catch (Exception)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { status = "unavailable" });
        }
    }
}
