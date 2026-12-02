using System.Security.Claims;
using Ibr.Application.External.Ceses;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging;
using Ibr.Web.External;

namespace Ibr.Web.External.Ceses;

public interface IExternalCesesSessionService
{
    Task<ExternalSessionDataDto?> GetAsync(CancellationToken cancellationToken = default);
}

internal sealed class ExternalCesesSessionService(
    AuthenticationStateProvider authenticationState,
    IExternalCesesAccessService accessService,
    ILogger<ExternalCesesSessionService> logger) : IExternalCesesSessionService
{
    public async Task<ExternalSessionDataDto?> GetAsync(CancellationToken cancellationToken = default)
    {
        var state = await authenticationState.GetAuthenticationStateAsync();
        var user = state.User;

        var portal = user.FindFirst(ExternalPortalAuth.PortalClaim)?.Value;
        if (!string.Equals(portal, "CesesLiquidaciones", StringComparison.Ordinal))
        {
            logger.LogDebug("Sesión externa ausente o de otro portal. PortalClaim={Portal}.", portal ?? "(sin claim)");
            return null;
        }

        var accessText = user.FindFirst(ExternalPortalAuth.AccessClaim)?.Value
            ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!long.TryParse(accessText, out var accesoId))
        {
            logger.LogDebug("Sesión externa sin AccesoID válido.");
            return null;
        }

        var resourceText = user.FindFirst(ExternalPortalAuth.ResourceClaim)?.Value;
        if (!int.TryParse(resourceText, out var recursoId))
        {
            logger.LogDebug("Sesión externa sin recurso autorizado. AccesoID={AccesoID}.", accesoId);
            return null;
        }

        var data = await accessService.GetAuthorizedAsync(accesoId, cancellationToken);
        if (data is null || data.CesadoProcesoID != recursoId)
        {
            logger.LogWarning(
                "Sesión externa denegada. AccesoID={AccesoID}; recurso de sesión={Recurso}; recurso autorizado={Autorizado}.",
                accesoId, recursoId, data?.CesadoProcesoID);
            return null;
        }

        logger.LogDebug("Sesión externa válida. Portal={Portal}; AccesoID={AccesoID}; recurso={Recurso}.", portal, accesoId, recursoId);
        return data;
    }
}
