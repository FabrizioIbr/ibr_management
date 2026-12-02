using Ibr.Application.Auth;
using Microsoft.Extensions.Options;

namespace Ibr.Web.Auth;

/// <summary>
/// Unifica el origen público cuando se entra por un túnel o proxy y evita que una redirección
/// generada internamente apunte a <c>localhost</c>. Las peticiones que sí llegan por localhost
/// no se tocan: en ese caso localhost es el host correcto.
/// </summary>
internal sealed class PublicOriginMiddleware
{
    private readonly RequestDelegate next;
    private readonly IOptions<EntraOptions> options;
    private readonly ILogger<PublicOriginMiddleware> logger;

    // Constructor público: UseMiddleware lo localiza por reflexión aunque la clase sea interna.
    public PublicOriginMiddleware(
        RequestDelegate next,
        IOptions<EntraOptions> options,
        ILogger<PublicOriginMiddleware> logger)
    {
        this.next = next;
        this.options = options;
        this.logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        var publicOrigin = options.Value.PublicOrigin;

        if (RequestOrigin.IsLoopback(request))
        {
            // Acceso directo por localhost: se respeta tal cual.
            await next(context);
            return;
        }

        // El proxy terminó TLS pero no reenvió X-Forwarded-Host: la petición parece local. Se
        // corrige con el origen público para que los enlaces y el redirect_uri no digan localhost.
        if (RequestOrigin.IsLoopbackHost(request.Host)
            && RequestOrigin.TryParseOrigin(publicOrigin, out var configured))
        {
            var origin = new Uri(configured);
            request.Scheme = origin.Scheme;
            request.Host = new HostString(origin.Authority);
            logger.LogDebug("Origen de la petición normalizado a {Origin} (el proxy no reenvió el host).", configured);
        }

        // Red de seguridad: cualquier Location absoluto hacia loopback se reescribe al host real
        // de la petición. Así una cookie, un challenge o un middleware anterior no puede devolver
        // al navegador a una URL de localhost que no existe para el usuario del túnel.
        context.Response.OnStarting(() =>
        {
            var location = context.Response.Headers.Location.ToString();
            if (RequestOrigin.IsAbsoluteLoopback(location, out var target))
            {
                var effective = RequestOrigin.Resolve(request, publicOrigin);
                context.Response.Headers.Location = RequestOrigin.Rebase(target, effective);
                logger.LogDebug("Location reescrito de {From} a {Origin}.", target, effective);
            }

            return Task.CompletedTask;
        });

        await next(context);
    }
}
