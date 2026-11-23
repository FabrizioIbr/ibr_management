using Ibr.Application.Auth;

namespace Ibr.Infrastructure.Auth;

/// <summary>
/// Política de contraseñas local basada en longitud y calidad, sin reglas de composición
/// (OWASP ASVS 2.1.1, 2.1.2, 2.1.9). No aplica rotación periódica ni longitud máxima corta.
/// </summary>
public sealed class PasswordPolicy : IPasswordPolicy
{
    public const int MinimumLength = 12;
    public const int MaximumLength = 128;

    /// <summary>Contraseñas tan comunes que no aportan nada aunque cumplan la longitud.</summary>
    private static readonly HashSet<string> Blocklist = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "password123", "contraseña", "contrasena", "123456789012", "qwertyuiopas",
        "administrador", "administrator", "bienvenido2025", "bienvenido2026", "ibrlatam2025",
        "ibrlatam2026", "ibrmanagement", "ibr.management", "portalcorporativo", "cambiar.clave"
    };

    public PasswordPolicyResult Validate(string? password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return PasswordPolicyResult.Invalid("La contraseña es obligatoria.");
        }

        if (password.Length < MinimumLength)
        {
            return PasswordPolicyResult.Invalid($"La contraseña debe tener al menos {MinimumLength} caracteres.");
        }

        if (password.Length > MaximumLength)
        {
            return PasswordPolicyResult.Invalid($"La contraseña no puede superar {MaximumLength} caracteres.");
        }

        if (password.Any(char.IsControl))
        {
            return PasswordPolicyResult.Invalid("La contraseña no admite caracteres de control.");
        }

        if (Blocklist.Contains(password))
        {
            return PasswordPolicyResult.Invalid("Esa contraseña es demasiado común. Elige otra.");
        }

        if (password.Distinct().Count() < 4 || HasLongSequence(password))
        {
            return PasswordPolicyResult.Invalid("La contraseña es demasiado repetitiva. Combina palabras distintas.");
        }

        return PasswordPolicyResult.Valid;
    }

    /// <summary>Detecta secuencias de teclado o numéricas de 8 o más caracteres consecutivos.</summary>
    private static bool HasLongSequence(string password)
    {
        const int RunLength = 8;
        if (password.Length < RunLength)
        {
            return false;
        }

        var ascending = 1;
        var descending = 1;

        for (var index = 1; index < password.Length; index++)
        {
            var delta = password[index] - password[index - 1];
            ascending = delta == 1 ? ascending + 1 : 1;
            descending = delta == -1 ? descending + 1 : 1;

            if (ascending >= RunLength || descending >= RunLength)
            {
                return true;
            }
        }

        return false;
    }
}
