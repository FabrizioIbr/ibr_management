using System.Security.Claims;
using Ibr.Api.Auth;
using Ibr.Application.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ibr.Web.Auth;

/// <summary>
/// Eventos del handler OIDC: convierte la identidad de Microsoft en la sesión de la aplicación.
/// No hay contraseña local; la cuenta debe existir y estar activa en <c>Usuarios</c>.
/// </summary>
public static class EntraOidcEvents
{
    /// <summary>
    /// Construye el Redirect URI con el mismo origen que está usando el navegador: localhost si
    /// se entró por localhost y el host del túnel si se entró por el túnel. Si el proxy no reenvió
    /// el host, <see cref="RequestOrigin"/> cae en <c>PublicOrigin</c>; nunca se fuerza el túnel
    /// sobre una sesión local.
    /// </summary>
    public static Task OnRedirectToIdentityProvider(RedirectContext context)
    {
        var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<EntraOptions>>().Value;
        var request = context.HttpContext.Request;

        var origin = RequestOrigin.Resolve(request, options.PublicOrigin);
        context.ProtocolMessage.RedirectUri =
            $"{origin.TrimEnd('/')}/{options.CallbackPath.TrimStart('/')}";

        return Task.CompletedTask;
    }

    public static async Task OnTokenValidated(TokenValidatedContext context)
    {
        var principal = context.Principal;
        if (principal is null)
        {
            context.Fail("No se recibió una identidad de Microsoft.");
            return;
        }

        var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<EntraOptions>>().Value;

        var tenantId = FindFirst(principal,
            "tid",
            "http://schemas.microsoft.com/identity/claims/tenantid");
        var objectId = FindFirst(principal,
            "oid",
            "http://schemas.microsoft.com/identity/claims/objectidentifier",
            "sub");
        var email = FindFirst(principal,
            "email",
            ClaimTypes.Email,
            "preferred_username",
            "upn",
            "unique_name");

        if (tenantId is null || objectId is null || email is null)
        {
            context.HttpContext.Items[OidcErrors.ItemKey] = OidcErrors.NotRegistered;
            context.Fail("El token de Microsoft no incluye tid, oid o correo.");
            return;
        }

        // El handler ya validó el emisor contra los inquilinos permitidos (EntraIssuerValidator).
        // Esta comparación sobre el claim tid es la segunda barrera, ya con el token en mano.
        if (!options.IsTenantAllowed(tenantId))
        {
            context.HttpContext.Items[OidcErrors.ItemKey] = OidcErrors.WrongTenant;
            context.Fail("El token pertenece a una organización no autorizada.");
            return;
        }

        var authService = context.HttpContext.RequestServices.GetRequiredService<IAuthService>();
        var user = await authService.ResolveEntraUserAsync(
            tenantId, objectId, email, context.HttpContext.RequestAborted);

        if (user is null)
        {
            context.HttpContext.Items[OidcErrors.ItemKey] = OidcErrors.NotRegistered;
            context.Fail("La cuenta no está registrada o está inactiva.");
            return;
        }

        context.Principal = AuthPrincipalFactory.Create(user, $"{tenantId}:{objectId}");
    }

    public static Task OnRemoteFailure(RemoteFailureContext context)
    {
        var error = context.HttpContext.Items[OidcErrors.ItemKey] as string;

        if (error is null)
        {
            var message = context.Failure?.Message ?? string.Empty;
            error = message.Contains("access_denied", StringComparison.OrdinalIgnoreCase)
                ? OidcErrors.Cancelled
                : OidcErrors.AuthError;
        }

        context.Response.Redirect($"/login?error={Uri.EscapeDataString(error)}");
        context.HandleResponse();

        return Task.CompletedTask;
    }

    private static string? FindFirst(ClaimsPrincipal principal, params string[] claimTypes)
    {
        foreach (var claimType in claimTypes)
        {
            var value = principal.FindFirst(claimType)?.Value;
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }
}
