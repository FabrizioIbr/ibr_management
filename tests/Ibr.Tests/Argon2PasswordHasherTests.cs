using Ibr.Domain.Entities;
using Ibr.Infrastructure.Auth;
using Microsoft.AspNetCore.Identity;

namespace Ibr.Tests;

public sealed class Argon2PasswordHasherTests
{
    private readonly Argon2PasswordHasher _hasher = new();
    private static readonly User Subject = new() { UserId = 1, Email = "prueba@ibr.com.pe" };

    [Fact]
    public void Hash_uses_argon2id_phc_format()
    {
        var hash = _hasher.HashPassword(Subject, "contrasena-suficientemente-larga");

        Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", hash, StringComparison.Ordinal);
        Assert.True(hash.Length < 255, "El hash debe caber en la columna de 255 caracteres.");
    }

    [Fact]
    public void Hash_is_salted()
    {
        var first = _hasher.HashPassword(Subject, "contrasena-suficientemente-larga");
        var second = _hasher.HashPassword(Subject, "contrasena-suficientemente-larga");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Correct_password_verifies()
    {
        var hash = _hasher.HashPassword(Subject, "contrasena-suficientemente-larga");

        var result = _hasher.VerifyHashedPassword(Subject, hash, "contrasena-suficientemente-larga");

        Assert.Equal(PasswordVerificationResult.Success, result);
    }

    [Fact]
    public void Wrong_password_fails()
    {
        var hash = _hasher.HashPassword(Subject, "contrasena-suficientemente-larga");

        var result = _hasher.VerifyHashedPassword(Subject, hash, "otra-contrasena-larga");

        Assert.Equal(PasswordVerificationResult.Failed, result);
    }

    [Fact]
    public void Legacy_pbkdf2_hash_asks_for_rehash()
    {
        var legacyHash = new PasswordHasher<User>().HashPassword(Subject, "clave-legacy-2024");

        var result = _hasher.VerifyHashedPassword(Subject, legacyHash, "clave-legacy-2024");

        Assert.Equal(PasswordVerificationResult.SuccessRehashNeeded, result);
    }

    [Fact]
    public void Legacy_pbkdf2_hash_with_wrong_password_fails()
    {
        var legacyHash = new PasswordHasher<User>().HashPassword(Subject, "clave-legacy-2024");

        var result = _hasher.VerifyHashedPassword(Subject, legacyHash, "incorrecta");

        Assert.Equal(PasswordVerificationResult.Failed, result);
    }

    [Fact]
    public void Empty_hash_fails()
    {
        Assert.Equal(
            PasswordVerificationResult.Failed,
            _hasher.VerifyHashedPassword(Subject, string.Empty, "lo-que-sea"));
    }

    [Fact]
    public void Tampered_memory_cost_is_rejected_without_allocating()
    {
        var hash = _hasher.HashPassword(Subject, "contrasena-suficientemente-larga");
        var tampered = hash.Replace("m=19456", "m=999999999", StringComparison.Ordinal);

        var result = _hasher.VerifyHashedPassword(Subject, tampered, "contrasena-suficientemente-larga");

        Assert.Equal(PasswordVerificationResult.Failed, result);
    }

    [Fact]
    public void Malformed_payload_fails()
    {
        Assert.Equal(
            PasswordVerificationResult.Failed,
            _hasher.VerifyHashedPassword(Subject, "$argon2id$v=19$m=abc,t=2,p=1$no$no", "x"));
    }
}
