namespace Ibr.Application.Auth;

/// <summary>Almacenes de usuario que puede autenticar el sistema.</summary>
public static class AuthUserStore
{
    /// <summary>Tabla <c>Usuarios</c> (entidad <c>AppUser</c>): cuentas nuevas.</summary>
    public const string App = "app";

    /// <summary>Tabla <c>Users</c>: datos legacy. Ya no autentica; se conserva por compatibilidad.</summary>
    public const string Legacy = "legacy";
}

/// <summary>
/// Revalida contra la base de datos que la sesión siga vigente (OWASP ASVS 3.3.1): si la cuenta se
/// desactiva o se elimina, la cookie deja de valer en la siguiente petición.
/// </summary>
public interface IUserSessionValidator
{
    Task<bool> IsValidAsync(int userId, CancellationToken cancellationToken = default);
}
