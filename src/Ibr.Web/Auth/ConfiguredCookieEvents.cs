using Ibr.Application.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace Ibr.Web.Auth;

/// <summary>
/// Valida la cookie en cada petición: caducidad absoluta y cuenta activa. Sin esto, desactivar un
/// usuario no cortaba una sesión ya abierta (OWASP ASVS 3.3.1). La consulta a la base se memoriza
/// durante <see cref="SecurityOptions.RevalidationMinutes"/> para no golpear la BD en cada render.
/// </summary>
public sealed class ConfiguredCookieEvents(
    IOptions<SecurityOptions> options,
    IUserSessionValidator sessionValidator,
    IImpersonationService impersonation,
    IMemoryCache cache,
    TimeProvider clock) : CookieAuthenticationEvents
{
    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var security = options.Value;
        var principal = context.Principal;

        if (principal?.Identity?.IsAuthenticated != true)
        {
            await RejectAsync(context);
            return;
        }

        var now = clock.GetUtcNow();
        if (context.Properties.IssuedUtc is { } issued
            && now - issued > TimeSpan.FromHours(Math.Max(1, security.AbsoluteHours)))
        {
            await RejectAsync(context);
            return;
        }

        var userId = principal.GetUserId();
        if (userId is null)
        {
            await RejectAsync(context);
            return;
        }

        if (principal.GetImpersonationLogId() is { } logId
            && principal.GetImpersonatedEmployeeId() is { } impersonatedEmployeeId)
        {
            var state = await impersonation.ValidateSessionAsync(
                userId.Value, logId, impersonatedEmployeeId, context.HttpContext.RequestAborted);

            if (!state.IsActive)
            {
                var clean = WithoutImpersonation(principal);
                var properties = context.Properties;

                context.Principal = clean;
                principal = clean;

                await context.HttpContext.SignInAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    clean,
                    new AuthenticationProperties
                    {
                        IsPersistent = properties.IsPersistent,
                        IssuedUtc = properties.IssuedUtc,
                        ExpiresUtc = properties.ExpiresUtc
                    });
            }
        }

        var cacheKey = $"ibr-session:{userId.Value}";
        if (cache.TryGetValue(cacheKey, out bool known) && known)
        {
            return;
        }

        var stillValid = await sessionValidator.IsValidAsync(userId.Value, context.HttpContext.RequestAborted);

        if (!stillValid)
        {
            await RejectAsync(context);
            return;
        }

        cache.Set(cacheKey, true, TimeSpan.FromMinutes(Math.Max(1, security.RevalidationMinutes)));
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    /// <summary>Devuelve el principal del actor sin ningún claim del modo Camaleón.</summary>
    private static ClaimsPrincipal WithoutImpersonation(ClaimsPrincipal current) =>
        new(new ClaimsIdentity(
            current.Claims.Where(claim => claim.Type is not (
                AuthClaims.ImpersonatedEmployeeId
                or AuthClaims.ImpersonatedName
                or AuthClaims.ImpersonationLogId
                or AuthClaims.ImpersonationExpiresAt
                or AuthClaims.ImpersonationRenewals)),
            CookieAuthenticationDefaults.AuthenticationScheme));

    /// <summary>
    /// En <c>/api</c> no se redirige al login: 401 sin sesión y 403 con sesión sin permiso, para
    /// que un cliente HTTP reciba el código real. El resto del sitio conserva la redirección.
    /// </summary>
    public override Task RedirectToLogin(RedirectContext<CookieAuthenticationOptions> context) =>
        RespondForApiOrRedirectAsync(context, StatusCodes.Status401Unauthorized);

    public override Task RedirectToAccessDenied(RedirectContext<CookieAuthenticationOptions> context) =>
        RespondForApiOrRedirectAsync(context, StatusCodes.Status403Forbidden);

    private static Task RespondForApiOrRedirectAsync(
        RedirectContext<CookieAuthenticationOptions> context,
        int statusCode)
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = statusCode;
            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    }
}
