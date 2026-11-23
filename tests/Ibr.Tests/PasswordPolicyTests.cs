using Ibr.Infrastructure.Auth;

namespace Ibr.Tests;

public sealed class PasswordPolicyTests
{
    private readonly PasswordPolicy _policy = new();

    [Theory]
    [InlineData("corta1!")]
    [InlineData("")]
    [InlineData("   ")]
    public void Rejects_short_or_empty_passwords(string password)
    {
        Assert.False(_policy.Validate(password).IsValid);
    }

    [Fact]
    public void Rejects_passwords_beyond_the_column_limit()
    {
        var password = new string('a', PasswordPolicy.MaximumLength + 1);

        Assert.False(_policy.Validate(password).IsValid);
    }

    [Fact]
    public void Rejects_common_passwords()
    {
        Assert.False(_policy.Validate("ibrlatam2026").IsValid);
        Assert.False(_policy.Validate("password123").IsValid);
    }

    [Fact]
    public void Rejects_repetitive_passwords()
    {
        Assert.False(_policy.Validate("aaaaaaaaaaaaaaaa").IsValid);
        Assert.False(_policy.Validate("123456789012").IsValid);
    }

    [Fact]
    public void Accepts_long_passphrase_without_composition_rules()
    {
        // Sin mayúsculas, números ni símbolos: ASVS 2.1.9 prohíbe exigir composición.
        var result = _policy.Validate("vaca morada salta cerco");

        Assert.True(result.IsValid, result.Error);
    }
}
