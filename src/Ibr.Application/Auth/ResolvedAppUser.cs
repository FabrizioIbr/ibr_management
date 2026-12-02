namespace Ibr.Application.Auth;

/// <summary>Cómo se llegó a la cuenta resuelta. Se registra en la auditoría de suplantación.</summary>
public enum AppUserResolution
{
    /// <summary>La cuenta apunta al vínculo exacto (EmployeeID) consultado.</summary>
    Exact = 0,

    /// <summary>La cuenta apunta a otro vínculo de la misma persona (vínculo re-creado en Buk).</summary>
    SamePerson = 1,

    /// <summary>Solo existe una cuenta inactiva para ese vínculo/persona.</summary>
    Inactive = 2
}

/// <summary>
/// Cuenta local resuelta para un empleado. <see cref="EmployeeId"/> es el vínculo al que apunta la
/// cuenta y puede diferir del empleado consultado cuando se resuelve por persona.
/// </summary>
public sealed record ResolvedAppUser(
    int UserId,
    int EmployeeId,
    int? PersonId,
    string FullName,
    string? EmailCorporativo,
    bool IsActive,
    bool CanImpersonate,
    IReadOnlyList<string> Roles,
    AppUserResolution Resolution);

/// <summary>
/// Directorio de cuentas de la aplicación. La persona (<c>Empleados.PersonID</c>) manda: un vínculo
/// nuevo del mismo <c>PersonID</c> resuelve a la cuenta que ya existía, en vez de dejar al usuario
/// sin acceso hasta que alguien lo vuelva a enlazar a mano.
/// </summary>
public interface IAppUserDirectory
{
    /// <summary>
    /// Resuelve la cuenta de un empleado. Orden: vínculo exacto activo (<see cref="AppUserResolution.Exact"/>)
    /// → otra cuenta activa de la misma persona (<see cref="AppUserResolution.SamePerson"/>).
    /// </summary>
    /// <param name="includeInactive">
    /// <c>false</c> por defecto: el camino seguro solo devuelve cuentas activas y, si solo hay una
    /// inactiva, devuelve <c>null</c> (el llamador debe denegar). <c>true</c> permite devolver una
    /// única cuenta inactiva marcada como <see cref="AppUserResolution.Inactive"/> para diagnóstico
    /// o para registrar el motivo del rechazo.
    /// </param>
    /// <remarks>Si hay ambigüedad devuelve <c>null</c>: nunca adivina.</remarks>
    Task<ResolvedAppUser?> ResolveByEmployeeAsync(
        int employeeId,
        bool includeInactive = false,
        CancellationToken cancellationToken = default);
}
