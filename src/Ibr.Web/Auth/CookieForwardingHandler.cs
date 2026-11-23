using Microsoft.AspNetCore.Http;

namespace Ibr.Web.Auth;

/// <summary>
/// Reenvía la cookie de sesión cuando la petición HTTP se origina dentro de una solicitud web.
/// En el circuito interactivo de Blazor no siempre hay HttpContext; en ese caso el cliente llamará
/// sin cookie y el endpoint responderá 401/403, que la UI muestra como error.
/// </summary>
public sealed class CookieForwardingHandler(IHttpContextAccessor httpContextAccessor) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var cookie = httpContextAccessor.HttpContext?.Request.Headers.Cookie.ToString();
        if (!string.IsNullOrWhiteSpace(cookie)
            && !request.Headers.Contains("Cookie"))
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
