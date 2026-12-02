using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace Ibr.Web.Auth;

/// <summary>
/// Convenciones de endpoints del circuito Blazor Server.
/// </summary>
public static class BlazorEndpointExtensions
{
    /// <summary>
    /// Marca como anónimos los endpoints internos del circuito Blazor Server
    /// (negotiate, initializers y WebSocket del hub). El cliente JS los necesita antes de que
    /// exista sesión para poder negociar el circuito; la autorización real se aplica por cookie/OIDC
    /// en cada petición y por componente con [Authorize]. No relaja el deny-by-default.
    /// </summary>
    public static RazorComponentsEndpointConventionBuilder AllowBlazorHubAnonymous(
        this RazorComponentsEndpointConventionBuilder builder,
        ILogger? logger = null)
    {
        builder.Add(endpointBuilder =>
        {
            if (endpointBuilder is not RouteEndpointBuilder { RoutePattern.RawText: { } raw })
            {
                return;
            }

            if (!IsBlazorHubPath(raw))
            {
                return;
            }

            // Idempotente: varias convenciones pueden tocar el mismo endpoint.
            if (endpointBuilder.Metadata.OfType<AllowAnonymousAttribute>().Any())
            {
                return;
            }

            endpointBuilder.Metadata.Add(new AllowAnonymousAttribute());
            logger?.LogDebug("Endpoint del hub Blazor marcado como anónimo: {Pattern}", raw);
        });

        return builder;
    }

    /// <summary>
    /// Las páginas Razor del portal externo son solo de presentación: aceptan GET y nunca
    /// deben competir con los POST de autenticación ni con el catch-all de errores.
    /// </summary>
    public static RazorComponentsEndpointConventionBuilder RestrictExternalCesesPagesToGet(
        this RazorComponentsEndpointConventionBuilder builder)
    {
        builder.Add(endpointBuilder =>
        {
            if (endpointBuilder is not RouteEndpointBuilder { RoutePattern.RawText: { } raw })
            {
                return;
            }

            if (!raw.StartsWith("/externo/ceses", StringComparison.OrdinalIgnoreCase)
                || IsBlazorHubPath(raw)
                || endpointBuilder.Metadata.OfType<HttpMethodMetadata>().Any())
            {
                return;
            }

            endpointBuilder.Metadata.Add(new HttpMethodMetadata(["GET"]));
        });

        return builder;
    }

    /// <summary>
    /// Matchea únicamente <c>_blazor</c> y sus subrutas (<c>_blazor/negotiate</c>, <c>_blazor/initializers</c>…),
    /// con o sin slash inicial. Rechaza prefijos parecidos como <c>_blazorfake</c>.
    /// </summary>
    internal static bool IsBlazorHubPath(string raw)
    {
        var span = raw.AsSpan();
        if (!span.IsEmpty && span[0] == '/')
        {
            span = span[1..];
        }

        return span.Equals("_blazor", StringComparison.OrdinalIgnoreCase)
            || span.StartsWith("_blazor/", StringComparison.OrdinalIgnoreCase);
    }
}
