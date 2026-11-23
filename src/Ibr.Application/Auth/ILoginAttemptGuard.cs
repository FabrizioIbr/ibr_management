namespace Ibr.Application.Auth;

/// <summary>
/// Frena la fuerza bruta contra el login local contando intentos fallidos por cuenta
/// (OWASP ASVS 2.2.1). El límite por IP lo aplica el middleware de rate limiting de la web.
/// </summary>
public interface ILoginAttemptGuard
{
    /// <summary>Indica si la cuenta está bloqueada y cuánto falta para reintentar.</summary>
    bool IsLocked(string email, out TimeSpan retryAfter);

    /// <summary>Suma un fallo; al llegar al umbral bloquea la cuenta.</summary>
    void RecordFailure(string email);

    /// <summary>Limpia el contador tras un login correcto.</summary>
    void RecordSuccess(string email);
}
