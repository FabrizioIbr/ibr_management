namespace Ibr.Application.Auth;

/// <summary>Resultado de validar una contraseña candidata.</summary>
public sealed record PasswordPolicyResult(bool IsValid, string? Error)
{
    public static PasswordPolicyResult Valid { get; } = new(true, null);

    public static PasswordPolicyResult Invalid(string error) => new(false, error);
}

/// <summary>
/// Reglas mínimas de contraseña local (OWASP ASVS 2.1): longitud y calidad, sin reglas de
/// composición que empujen a patrones predecibles.
/// </summary>
public interface IPasswordPolicy
{
    PasswordPolicyResult Validate(string? password);
}
