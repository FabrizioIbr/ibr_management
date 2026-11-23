using Ibr.Application.Auth;
using Ibr.Infrastructure.Auth;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class LoginAttemptGuardTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 5, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Account_is_free_below_the_threshold()
    {
        var clock = new FixedClock(Start);
        var guard = Create(clock, maxFailedAttempts: 3);

        guard.RecordFailure("usuario@ibr.com.pe");
        guard.RecordFailure("usuario@ibr.com.pe");

        Assert.False(guard.IsLocked("usuario@ibr.com.pe", out _));
    }

    [Fact]
    public void Account_locks_when_threshold_is_reached()
    {
        var clock = new FixedClock(Start);
        var guard = Create(clock, maxFailedAttempts: 3);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            guard.RecordFailure("usuario@ibr.com.pe");
        }

        Assert.True(guard.IsLocked("usuario@ibr.com.pe", out var retryAfter));
        Assert.True(retryAfter > TimeSpan.Zero);
        Assert.True(retryAfter <= TimeSpan.FromMinutes(15));
    }

    [Fact]
    public void Lock_expires_after_the_configured_window()
    {
        var clock = new FixedClock(Start);
        var guard = Create(clock, maxFailedAttempts: 1, lockoutMinutes: 10);

        guard.RecordFailure("usuario@ibr.com.pe");
        Assert.True(guard.IsLocked("usuario@ibr.com.pe", out _));

        clock.Advance(TimeSpan.FromMinutes(11));

        Assert.False(guard.IsLocked("usuario@ibr.com.pe", out _));
    }

    [Fact]
    public void Successful_login_clears_the_counter()
    {
        var clock = new FixedClock(Start);
        var guard = Create(clock, maxFailedAttempts: 3);

        guard.RecordFailure("usuario@ibr.com.pe");
        guard.RecordFailure("usuario@ibr.com.pe");
        guard.RecordSuccess("usuario@ibr.com.pe");

        guard.RecordFailure("usuario@ibr.com.pe");
        guard.RecordFailure("usuario@ibr.com.pe");

        Assert.False(guard.IsLocked("usuario@ibr.com.pe", out _));
    }

    [Fact]
    public void Account_key_ignores_case_and_surrounding_spaces()
    {
        var clock = new FixedClock(Start);
        var guard = Create(clock, maxFailedAttempts: 1);

        guard.RecordFailure("  Usuario@IBR.com.pe ");

        Assert.True(guard.IsLocked("usuario@ibr.com.pe", out _));
    }

    [Fact]
    public void Accounts_are_isolated()
    {
        var clock = new FixedClock(Start);
        var guard = Create(clock, maxFailedAttempts: 1);

        guard.RecordFailure("usuario@ibr.com.pe");

        Assert.False(guard.IsLocked("otro@ibr.com.pe", out _));
    }

    private static LoginAttemptGuard Create(TimeProvider clock, int maxFailedAttempts, int lockoutMinutes = 15) =>
        new(
            Options.Create(new SecurityOptions
            {
                MaxFailedAttempts = maxFailedAttempts,
                LockoutMinutes = lockoutMinutes
            }),
            clock);
}
