using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ibr.Domain.Entities;
using Konscious.Security.Cryptography;
using Microsoft.AspNetCore.Identity;

namespace Ibr.Infrastructure.Auth;

/// <summary>
/// Hash de contraseñas con Argon2id en formato PHC (<c>$argon2id$v=19$m=...,t=...,p=...$salt$hash</c>).
/// Conserva la verificación de los hashes PBKDF2 anteriores (formato v3 de ASP.NET Identity) para
/// que las cuentas existentes sigan entrando: al validar uno antiguo devuelve
/// <see cref="PasswordVerificationResult.SuccessRehashNeeded"/> y AuthService lo migra a Argon2id.
/// </summary>
public sealed class Argon2PasswordHasher : IPasswordHasher<User>
{
    private const string Prefix = "$argon2id$v=19$";
    private const int SaltSize = 16;
    private const int HashSize = 32;

    // Parámetros mínimos recomendados por OWASP para Argon2id (19 MiB, 2 iteraciones, 1 hilo).
    private const int DefaultMemoryKib = 19_456;
    private const int DefaultIterations = 2;
    private const int DefaultParallelism = 1;

    // Techos de sanidad: un hash manipulado no debe poder agotar la memoria del servidor.
    private const int MaxMemoryKib = 262_144;
    private const int MaxIterations = 10;
    private const int MaxParallelism = 16;

    private readonly PasswordHasher<User> _legacy = new();

    /// <summary>
    /// Hash de relleno para igualar el costo cuando el correo no existe. Se calcula una sola vez
    /// por proceso (19 MiB) y nunca se asocia a una cuenta real.
    /// </summary>
    private static readonly Lazy<string> TimingPad = new(() =>
        new Argon2PasswordHasher().HashPassword(new User(), "relleno-de-tiempo-constante"));

    /// <summary>
    /// Verifica contra el hash de relleno y descarta el resultado. Mantiene constante el tiempo de
    /// respuesta del login para que no revele qué cuentas existen (ASVS 2.2.1).
    /// </summary>
    public void VerifyTimingPad(string password) =>
        VerifyHashedPassword(new User(), TimingPad.Value, password);

    public string HashPassword(User user, string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Derive(password, salt, DefaultMemoryKib, DefaultIterations, DefaultParallelism, HashSize);

        return FormattableString.Invariant(
            $"{Prefix}m={DefaultMemoryKib},t={DefaultIterations},p={DefaultParallelism}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}");
    }

    public PasswordVerificationResult VerifyHashedPassword(User user, string hashedPassword, string providedPassword)
    {
        if (string.IsNullOrEmpty(hashedPassword))
        {
            return PasswordVerificationResult.Failed;
        }

        if (hashedPassword.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return VerifyArgon2(hashedPassword, providedPassword ?? string.Empty)
                ? PasswordVerificationResult.Success
                : PasswordVerificationResult.Failed;
        }

        // Formato anterior (PBKDF2 de Identity). Si la contraseña es correcta hay que rehashear.
        return _legacy.VerifyHashedPassword(user, hashedPassword, providedPassword) switch
        {
            PasswordVerificationResult.Success => PasswordVerificationResult.SuccessRehashNeeded,
            var result => result
        };
    }

    private static bool VerifyArgon2(string encoded, string password)
    {
        var payload = encoded[Prefix.Length..];
        var parts = payload.Split('$');

        if (parts.Length != 3
            || !TryReadParameters(parts[0], out var memoryKib, out var iterations, out var parallelism))
        {
            return false;
        }

        var salt = DecodeBase64(parts[1]);
        var expected = DecodeBase64(parts[2]);

        if (salt is null || expected is null || expected.Length == 0)
        {
            return false;
        }

        var actual = Derive(password, salt, memoryKib, iterations, parallelism, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static bool TryReadParameters(string section, out int memoryKib, out int iterations, out int parallelism)
    {
        memoryKib = 0;
        iterations = 0;
        parallelism = 0;

        foreach (var pair in section.Split(','))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0
                || !int.TryParse(pair[(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                return false;
            }

            switch (pair[..separator])
            {
                case "m": memoryKib = value; break;
                case "t": iterations = value; break;
                case "p": parallelism = value; break;
                default: return false;
            }
        }

        return memoryKib is > 0 and <= MaxMemoryKib
            && iterations is > 0 and <= MaxIterations
            && parallelism is > 0 and <= MaxParallelism;
    }

    private static byte[]? DecodeBase64(string value)
    {
        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static byte[] Derive(
        string password,
        byte[] salt,
        int memoryKib,
        int iterations,
        int parallelism,
        int hashSize)
    {
        var passwordBytes = Encoding.UTF8.GetBytes(password);
        try
        {
            using var argon2 = new Argon2id(passwordBytes)
            {
                Salt = salt,
                MemorySize = memoryKib,
                Iterations = iterations,
                DegreeOfParallelism = parallelism
            };

            return argon2.GetBytes(hashSize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }
}
