using System.Security.Claims;
using Ibr.Application.Auth;
using Ibr.Application.Vacations.Indicators;
using Ibr.Infrastructure.Vacations.Indicators;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Ibr.Api.Controllers;

public sealed record IndicatorOpeningVersionRequest(short ExpectedCurrentVersion, bool AllowOffSchedule);

[ApiController]
[Authorize(Policy = PortalPolicies.IntegrationsAdmin)]
[Route("api/vacaciones/indicadores")]
public sealed class IndicatorOpeningVersionController(
    IIndicatorOpeningVersionService openingVersions,
    ILogger<IndicatorOpeningVersionController> logger) : ControllerBase
{
    [HttpPost("ciclos/2026-12/apertura/versiones")]
    [ProducesResponseType<IndicatorOpeningVersionResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<IndicatorOpeningVersionResult>> CreateNextDecember2026OpeningVersion(
        [FromBody] IndicatorOpeningVersionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ExpectedCurrentVersion < 0)
            return BadRequest(new ProblemDetails { Title = "Versión previa no válida" });
        if (!request.AllowOffSchedule)
            return BadRequest(new ProblemDetails
            {
                Title = "Confirma expresamente la captura fuera de calendario",
                Detail = "La apertura de diciembre 2026 está fuera de su fecha programada. Envía AllowOffSchedule=true para autorizar esta condición."
            });

        var actor = User.FindFirstValue(ClaimTypes.Email)
                    ?? User.FindFirstValue("email")
                    ?? User.FindFirstValue("preferred_username")
                    ?? User.Identity?.Name;
        if (string.IsNullOrWhiteSpace(actor)) return Forbid();
        logger.LogInformation(
            "Solicitud de versionado de apertura recibida: actor={Actor}; ciclo=2026-12; versionEsperada={ExpectedVersion}; fueraCalendario={AllowOffSchedule}.",
            actor, request.ExpectedCurrentVersion, request.AllowOffSchedule);

        try
        {
            var result = await openingVersions.CaptureNextOpeningVersionAsync(
                2026, 12, request.ExpectedCurrentVersion, request.AllowOffSchedule, cancellationToken);
            logger.LogInformation(
                "Solicitud administrativa de nueva apertura de Indicadores: actor={Actor}; ciclo=2026-12; versiónAnterior={PreviousVersion}; versiónNueva={NewVersion}.",
                actor, result.PreviousCaptureVersion, result.CaptureVersion);
            return Ok(result);
        }
        catch (ImpersonationWriteDeniedException)
        {
            return Forbid();
        }
        catch (IndicatorOpeningVersionConflictException exception)
        {
            return Conflict(new ProblemDetails { Title = "La versión de apertura cambió", Detail = exception.Message });
        }
        catch (IndicatorOpeningCaptureFailedException exception)
        {
            return Conflict(new ProblemDetails { Title = "No se pudo generar la captura oficial", Detail = exception.Message });
        }
    }
}
