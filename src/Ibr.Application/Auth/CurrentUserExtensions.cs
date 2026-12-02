using System.Globalization;
using System.Security.Claims;

namespace Ibr.Application.Auth;

/// <summary>
/// Punto único para saber "quién está viendo el sistema". Toda vista o controlador que necesite el
/// empleado actual debe usar <see cref="GetCurrentEmployeeId"/>: devuelve el empleado suplantado si
/// hay modo Camaleón activo y, si no, el empleado real de la cuenta.
/// </summary>
public static class CurrentUserExtensions
{
    public static int? GetUserId(this ClaimsPrincipal user) =>
        Parse(Value(user, ClaimTypes.NameIdentifier));

    /// <summary>Empleado de la cuenta autenticada, sin tener en cuenta la suplantación.</summary>
    public static int? GetRealEmployeeId(this ClaimsPrincipal user) =>
        Parse(Value(user, AuthClaims.EmployeeId));

    /// <summary>
    /// Empleado efectivo de la sesión: el suplantado si el modo Camaleón está activo; si no, el real.
    /// </summary>
    public static int? GetCurrentEmployeeId(this ClaimsPrincipal user) =>
        Parse(Value(user, AuthClaims.ImpersonatedEmployeeId)) ?? user.GetRealEmployeeId();

    /// <summary>Alias de <see cref="GetCurrentEmployeeId"/>.</summary>
    public static int? GetEmployeeId(this ClaimsPrincipal user) => user.GetCurrentEmployeeId();

    public static bool IsImpersonating(this ClaimsPrincipal user) =>
        Parse(Value(user, AuthClaims.ImpersonatedEmployeeId)) is not null;

    public static int? GetImpersonatedEmployeeId(this ClaimsPrincipal user) =>
        Parse(Value(user, AuthClaims.ImpersonatedEmployeeId));

    public static string? GetImpersonatedName(this ClaimsPrincipal user) =>
        Value(user, AuthClaims.ImpersonatedName);

    public static bool CanImpersonate(this ClaimsPrincipal user) =>
        string.Equals(Value(user, AuthClaims.CanImpersonate), "true", StringComparison.OrdinalIgnoreCase);

    public static DateTime? GetImpersonationExpiresAt(this ClaimsPrincipal user) =>
        DateTime.TryParse(Value(user, AuthClaims.ImpersonationExpiresAt), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;

    public static int GetImpersonationRenewals(this ClaimsPrincipal user) =>
        int.TryParse(Value(user, AuthClaims.ImpersonationRenewals), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : 0;

    public static int? GetImpersonationLogId(this ClaimsPrincipal user) =>
        Parse(Value(user, AuthClaims.ImpersonationLogId));

    // ClaimsPrincipal.FindFirstValue vive en ASP.NET Core; Application no referencia ese stack.
    private static string? Value(ClaimsPrincipal user, string claimType) =>
        user.FindFirst(claimType)?.Value;

    private static int? Parse(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : null;
}
