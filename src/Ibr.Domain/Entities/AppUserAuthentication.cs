namespace Ibr.Domain.Entities;

/// <summary>
/// Formas de autenticarse de una cuenta (<c>Usuarios.AuthenticationSource</c>). Es una columna con
/// <c>CHECK</c>: usa estas constantes, no literales.
/// </summary>
public static class AppUserAuthentication
{
    /// <summary>Solo usuario y contraseña local. Cuentas de servicio y acceso de emergencia.</summary>
    public const string Local = "Local";

    /// <summary>Solo Microsoft Entra ID; el login con contraseña se rechaza.</summary>
    public const string EntraId = "EntraId";

    /// <summary>Admite ambos caminos.</summary>
    public const string Both = "Both";

    public static readonly string[] All = [Local, EntraId, Both];
}
