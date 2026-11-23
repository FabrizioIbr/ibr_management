using System.Security.Claims;
using Ibr.Application.Auth;
using Ibr.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using System.Text.Encodings.Web;

namespace Ibr.Tests.Web;

/// <summary>
/// Esquema de autenticación SOLO para pruebas de integración. No existe en producción.
/// El usuario se elige con la cabecera <c>X-Test-UserId</c> (y opcionalmente <c>X-Test-EmployeeId</c>).
/// Sin cabecera no hay sesión (401). Los roles se leen de la BD para que las políticas de rol
/// reflejen los datos sembrados.
/// </summary>
public sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IDbContextFactory<IbrDbContext> dbContextFactory)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    public const string UserIdHeader = "X-Test-UserId";
    public const string EmployeeIdHeader = "X-Test-EmployeeId";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(UserIdHeader, out var raw) || !int.TryParse(raw, out var userId))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(ClaimTypes.Name, $"Test User {userId}")
        };

        if (Request.Headers.TryGetValue(EmployeeIdHeader, out var rawEmployee)
            && int.TryParse(rawEmployee, out var employeeId))
        {
            claims.Add(new Claim(AuthClaims.EmployeeId, employeeId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        using var db = dbContextFactory.CreateDbContext();
        var roles = db.AppUsers
            .AsNoTracking()
            .Where(user => user.UserId == userId)
            .SelectMany(user => user.Roles.Select(role => role.RoleName))
            .ToList();

        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));

        var canImpersonate = db.AppUsers.AsNoTracking()
            .Where(user => user.UserId == userId)
            .Select(user => user.CanImpersonate)
            .FirstOrDefault();
        claims.Add(new Claim(AuthClaims.CanImpersonate, canImpersonate ? "true" : "false"));

        if (Request.Headers.TryGetValue("X-Test-ImpersonatedEmployeeId", out var impersonatedRaw)
            && int.TryParse(impersonatedRaw, out var impersonatedEmployeeId))
        {
            claims.Add(new Claim(AuthClaims.ImpersonatedEmployeeId, impersonatedEmployeeId.ToString()));
            claims.Add(new Claim(AuthClaims.ImpersonatedName, Request.Headers["X-Test-ImpersonatedName"].ToString() ?? "Suplantado"));
            claims.Add(new Claim(AuthClaims.ImpersonationLogId, Request.Headers["X-Test-ImpersonationLogId"].ToString() is { Length: > 0 } logId ? logId : "1"));
        }

        var identity = new ClaimsIdentity(claims, SchemeName, ClaimTypes.Name, ClaimTypes.Role);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
