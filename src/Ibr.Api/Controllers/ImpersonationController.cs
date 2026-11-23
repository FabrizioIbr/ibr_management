using System.Security.Claims;
using Ibr.Api.Auth;
using Ibr.Application.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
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
    TimeProvider clock,
    ILogger<ImpersonationController> logger) : ControllerBase
{
    [HttpPost]
    [IgnoreAntiforgeryToken]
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
            User, result.EmployeeId, result.EmployeeName, result.LogId);

        await SignInAsync(principal);

        logger.LogWarning(
            "Suplantación iniciada. Admin={AdminUserId} Empleado={EmployeeId} Registro={LogId}",
            adminUserId.Value, result.EmployeeId, result.LogId);

        return Ok(new { employeeId = result.EmployeeId, employeeName = result.EmployeeName });
    }

    [HttpPost("stop")]
    [IgnoreAntiforgeryToken]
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
