using System.Security.Claims;
using Ibr.Api.Auth;
using Ibr.Application.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Ibr.Api.Controllers;

/// <summary>
/// Modo Camaleón: un super administrador (<c>Usuarios.CanImpersonate</c>) adopta la vista de otro
/// empleado sin volver a autenticarse. Cada inicio y fin queda en <c>Log_Impersonation</c>.
/// </summary>
[ApiController]
[Authorize(Policy = Ibr.Application.Auth.PortalPolicies.ActorCanImpersonate)]
[Route("api/impersonation")]
public sealed class ImpersonationController(
    IImpersonationService impersonation,
    IAntiforgery antiforgery,
    TimeProvider clock,
    ILogger<ImpersonationController> logger) : ControllerBase
{
    [HttpPost]
    [Ibr.Api.Auth.ValidateAntiforgeryHeader]
    public async Task<IActionResult> Start(
        [FromBody] ImpersonationRequest request,
        CancellationToken cancellationToken)
    {
        var adminUserId = User.GetUserId();
        if (adminUserId is null)
        {
            return Unauthorized();
        }

        var result = await impersonation.StartAsync(adminUserId.Value, request.EmployeeId, HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken);

        if (!result.Success)
        {
            return result.Forbidden
                ? Forbid()
                : BadRequest(new { message = result.Error });
        }

        var principal = AuthPrincipalFactory.WithImpersonation(
            User, result.EmployeeId, result.EmployeeName, result.LogId, result.ExpiresAtUtc, result.Renewals);

        await SignInAsync(principal);

        logger.LogWarning(
            "Suplantación iniciada. Admin={AdminUserId} Empleado={EmployeeId} Registro={LogId} Expira={ExpiresAtUtc}",
            adminUserId.Value, result.EmployeeId, result.LogId, result.ExpiresAtUtc);

        return Ok(new
        {
            employeeId = result.EmployeeId,
            employeeName = result.EmployeeName,
            expiresAtUtc = result.ExpiresAtUtc,
            renewals = result.Renewals
        });
    }

    /// <summary>Renueva la ventana vigente; el tope absoluto y las renovaciones se validan en el log.</summary>
    [HttpPost("renew")]
    [Ibr.Api.Auth.ValidateAntiforgeryHeader]
    public async Task<IActionResult> Renew(CancellationToken cancellationToken)
    {
        var adminUserId = User.GetUserId();
        var logId = User.GetImpersonationLogId();
        var employeeId = User.GetImpersonatedEmployeeId();

        if (adminUserId is null || logId is null || employeeId is null)
        {
            return NoContent();
        }

        var result = await impersonation.RenewAsync(
            adminUserId.Value, logId.Value, employeeId.Value, cancellationToken);

        if (!result.Success)
        {
            if (result.Expired)
            {
                await SignInAsync(AuthPrincipalFactory.WithoutImpersonation(User));
                logger.LogWarning(
                    "Suplantación expirada y retirada. Admin={AdminUserId} Registro={LogId}",
                    adminUserId.Value, logId.Value);
            }

            return Conflict(new { message = result.Error });
        }

        var principal = AuthPrincipalFactory.WithImpersonation(
            User,
            employeeId.Value,
            User.GetImpersonatedName() ?? string.Empty,
            logId.Value,
            result.ExpiresAtUtc,
            result.Renewals);

        await SignInAsync(principal);

        logger.LogInformation(
            "Suplantación renovada. Admin={AdminUserId} Registro={LogId} Renovaciones={Renewals}",
            adminUserId.Value, logId.Value, result.Renewals);

        return Ok(new { expiresAtUtc = result.ExpiresAtUtc, renewals = result.Renewals });
    }

    [HttpGet("antiforgery")]
    public IActionResult AntiforgeryToken()
    {
        var tokens = antiforgery.GetAndStoreTokens(HttpContext);
        return Ok(new { token = tokens.RequestToken });
    }

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken cancellationToken)
    {
        var actorId = User.GetUserId();
        var logId = User.GetImpersonationLogId();
        var employeeId = User.GetImpersonatedEmployeeId();

        if (actorId is null || logId is null || employeeId is null)
        {
            return Ok(new { impersonating = false });
        }

        var state = await impersonation.ValidateSessionAsync(
            actorId.Value, logId.Value, employeeId.Value, cancellationToken);

        return Ok(new
        {
            impersonating = state.IsActive,
            employeeName = state.IsActive ? User.GetImpersonatedName() : null,
            expiresAtUtc = state.ExpiresAtUtc,
            renewals = state.Renewals
        });
    }

    [HttpPost("stop")]
    [Ibr.Api.Auth.ValidateAntiforgeryHeader]
    public async Task<IActionResult> Stop(CancellationToken cancellationToken)
    {
        if (!User.IsImpersonating())
        {
            return NoContent();
        }

        if (User.GetImpersonationLogId() is { } logId)
        {
            await impersonation.EndAsync(logId, cancellationToken);
            logger.LogInformation("Suplantación finalizada. Registro={LogId}", logId);
        }

        await SignInAsync(AuthPrincipalFactory.WithoutImpersonation(User));

        return NoContent();
    }

    /// <summary>Reemite la cookie conservando su vigencia absoluta original.</summary>
    private async Task SignInAsync(ClaimsPrincipal principal)
    {
        var current = await HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var properties = current.Properties;

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            new AuthenticationProperties
            {
                IsPersistent = properties?.IsPersistent ?? false,
                IssuedUtc = properties?.IssuedUtc ?? clock.GetUtcNow(),
                ExpiresUtc = properties?.ExpiresUtc
            });
    }
}
