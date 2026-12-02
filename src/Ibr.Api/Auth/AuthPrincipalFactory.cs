using System.Globalization;
using System.Security.Claims;
using Ibr.Application.Auth;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Ibr.Api.Auth;

/// <summary>
/// Construye el <see cref="ClaimsPrincipal"/> de la sesión. Es el único lugar que traduce los datos
/// de la cuenta a claims, para que el login de Microsoft y la suplantación emitan exactamente el
/// mismo conjunto.
/// </summary>
public static class AuthPrincipalFactory
{
    public static ClaimsPrincipal Create(AuthenticatedUserDto user, string? externalSubject = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString(CultureInfo.InvariantCulture)),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Name, user.FullName),
            new(AuthClaims.UserStore, AuthUserStore.App),
            new(AuthClaims.CanImpersonate, user.CanImpersonate ? "true" : "false")
        };

        if (!string.IsNullOrWhiteSpace(externalSubject))
        {
            claims.Add(new Claim(AuthClaims.ExternalSubject, externalSubject));
        }

        if (user.EmployeeId is { } employeeId)
        {
            claims.Add(new Claim(AuthClaims.EmployeeId, employeeId.ToString(CultureInfo.InvariantCulture)));
        }

        claims.AddRange(user.Roles.Select(role => new Claim(ClaimTypes.Role, role)));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }

    /// <summary>
    /// Conserva el principal autenticado y le agrega el empleado suplantado. El claim
    /// <see cref="AuthClaims.EmployeeId"/> (empleado real) no se toca.
    /// </summary>
    public static ClaimsPrincipal WithImpersonation(
        ClaimsPrincipal current,
        int employeeId,
        string employeeName,
        int logId,
        DateTime? expiresAtUtc = null,
        int renewals = 0)
    {
        var claims = CopyWithoutImpersonation(current);

        claims.Add(new Claim(AuthClaims.ImpersonatedEmployeeId, employeeId.ToString(CultureInfo.InvariantCulture)));
        claims.Add(new Claim(AuthClaims.ImpersonatedName, employeeName));
        claims.Add(new Claim(AuthClaims.ImpersonationLogId, logId.ToString(CultureInfo.InvariantCulture)));
        claims.Add(new Claim(AuthClaims.ImpersonationRenewals, renewals.ToString(CultureInfo.InvariantCulture)));

        if (expiresAtUtc is { } expires)
        {
            claims.Add(new Claim(AuthClaims.ImpersonationExpiresAt, expires.ToString("O", CultureInfo.InvariantCulture)));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }

    /// <summary>Devuelve el principal original sin los claims del modo Camaleón.</summary>
    public static ClaimsPrincipal WithoutImpersonation(ClaimsPrincipal current) =>
        new(new ClaimsIdentity(CopyWithoutImpersonation(current), CookieAuthenticationDefaults.AuthenticationScheme));

    private static List<Claim> CopyWithoutImpersonation(ClaimsPrincipal current) =>
        current.Claims
            .Where(claim => claim.Type != AuthClaims.ImpersonatedEmployeeId
                && claim.Type != AuthClaims.ImpersonatedName
                && claim.Type != AuthClaims.ImpersonationLogId
                && claim.Type != AuthClaims.ImpersonationExpiresAt
                && claim.Type != AuthClaims.ImpersonationRenewals)
            .Select(claim => new Claim(claim.Type, claim.Value, claim.ValueType, claim.Issuer))
            .ToList();
}
