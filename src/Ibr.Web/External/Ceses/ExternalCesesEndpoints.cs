using System.Security.Claims;
using Ibr.Application.External.Ceses;
using Ibr.Web.External;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ibr.Web.External.Ceses;

public static class ExternalCesesEndpoints
{
    private const string Scheme = ExternalPortalAuth.Scheme;
    private const string AuthBase = "/externo/ceses/auth";
    private const string VerificationPath = "/externo/ceses/verificacion";
    private const string UnavailablePath = "/externo/ceses/informacion-no-disponible";

    public static IEndpointRouteBuilder MapExternalCesesEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost($"{AuthBase}/solicitar", (Delegate)SolicitarOtpAsync).AllowAnonymous().RequireRateLimiting("ExternalCeses");
        app.MapPost($"{AuthBase}/verificar", (Delegate)VerificarOtpAsync).AllowAnonymous().RequireRateLimiting("ExternalCeses");
        app.MapPost($"{AuthBase}/reenviar", (Delegate)ReenviarOtpAsync).AllowAnonymous().RequireRateLimiting("ExternalCeses");
        app.MapPost($"{AuthBase}/salir", (Delegate)SalirAsync).AllowAnonymous().RequireRateLimiting("ExternalCeses");
        return app;
    }

    private static async Task<IResult> SolicitarOtpAsync(
        HttpContext context,
        IExternalCesesAccessService accessService)
    {
        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        var token = form["token"].ToString();
        try
        {
            await accessService.RequestOtpAsync(token, context.RequestAborted);
            await accessService.LogAsync(null, null, $"{AuthBase}/solicitar", "otp_solicitado", context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString(), context.RequestAborted);
            return Results.Redirect(BuildVerificationUrl(token));
        }
        catch (ExternalCesesAccessException exception) when (!string.IsNullOrWhiteSpace(token))
        {
            await accessService.LogAsync(null, null, $"{AuthBase}/solicitar", "denegado", context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString(), context.RequestAborted);
            return Results.Redirect(BuildVerificationUrl(token, exception.Code));
        }
        catch
        {
            await accessService.LogAsync(null, null, $"{AuthBase}/solicitar", "denegado", context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString(), context.RequestAborted);
            return Results.Redirect(UnavailablePath);
        }
    }

    private static async Task<IResult> VerificarOtpAsync(
        HttpContext context,
        IExternalCesesAccessService accessService)
    {
        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        var token = form["token"].ToString();
        var code = form["code"].ToString();
        try
        {
            var session = await accessService.VerifyOtpAsync(token, code, context.RequestAborted);
            if (session is null) return Results.Redirect(UnavailablePath);

            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, session.AccesoID.ToString()),
                new Claim(ExternalPortalAuth.PortalClaim, "CesesLiquidaciones"),
                new Claim(ExternalPortalAuth.AccessClaim, session.AccesoID.ToString()),
                new Claim(ExternalPortalAuth.ResourceClaim, session.CesadoProcesoID.ToString())
            ], Scheme);
            await context.SignInAsync(Scheme, new ClaimsPrincipal(identity), new AuthenticationProperties
            {
                IsPersistent = false,
                ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(30)
            });
            var authLogger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ExternalPortalAuth");
            authLogger.LogInformation(
                "OTP verificado y sesión externa emitida. Portal={Portal}; AccesoID={AccesoID}; Recurso={Recurso}; Esquema={Scheme}; Cookie={Cookie}; Path={Path}.",
                "CesesLiquidaciones", session.AccesoID, session.CesadoProcesoID, Scheme, ExternalPortalAuth.CookieName, ExternalPortalAuth.CookiePath);
            await accessService.LogAsync(session.AccesoID, session.CesadoProcesoID, $"{AuthBase}/verificar", "verificado", context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString(), context.RequestAborted);
            return Results.Redirect("/externo/ceses/seguimiento");
        }
        catch (ExternalCesesAccessException exception)
        {
            await accessService.LogAsync(null, null, $"{AuthBase}/verificar", "denegado", context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString(), context.RequestAborted);
            return Results.Redirect(BuildVerificationUrl(token, exception.Code));
        }
        catch
        {
            await accessService.LogAsync(null, null, $"{AuthBase}/verificar", "denegado", context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString(), context.RequestAborted);
            return Results.Redirect(string.IsNullOrWhiteSpace(token) ? UnavailablePath : BuildVerificationUrl(token, "error"));
        }
    }

    private static async Task<IResult> ReenviarOtpAsync(
        HttpContext context,
        IExternalCesesAccessService accessService)
    {
        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        var token = form["token"].ToString();
        try
        {
            await accessService.RequestOtpAsync(token, context.RequestAborted);
            await accessService.LogAsync(null, null, $"{AuthBase}/reenviar", "otp_reenviado", context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString(), context.RequestAborted);
            return Results.Redirect(BuildVerificationUrl(token, resent: true));
        }
        catch (ExternalCesesAccessException exception) when (!string.IsNullOrWhiteSpace(token))
        {
            await accessService.LogAsync(null, null, $"{AuthBase}/reenviar", "denegado", context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString(), context.RequestAborted);
            return Results.Redirect(BuildVerificationUrl(token, exception.Code));
        }
        catch
        {
            await accessService.LogAsync(null, null, $"{AuthBase}/reenviar", "denegado", context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString(), context.RequestAborted);
            return Results.Redirect(UnavailablePath);
        }
    }

    private static async Task<IResult> SalirAsync(HttpContext context)
    {
        await context.SignOutAsync(Scheme);
        return Results.Redirect("/externo/ceses");
    }

    private static string BuildVerificationUrl(string token, string? error = null, bool resent = false)
    {
        var url = $"{VerificationPath}?t={Uri.EscapeDataString(token)}";
        if (!string.IsNullOrWhiteSpace(error)) url += $"&e={Uri.EscapeDataString(error)}";
        if (resent) url += "&r=1";
        return url;
    }
}
