using System.Collections.Concurrent;
using Ibr.Application.Auth;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Auth;

/// <summary>
/// Contador de fallos por cuenta con bloqueo temporal (OWASP ASVS 2.2.1). Vive en memoria: en un
/// despliegue con varias instancias el límite es por instancia. Si se necesita compartido, se
/// sustituye esta clase por una implementación con caché distribuida sin tocar los llamadores.
/// </summary>
public sealed class LoginAttemptGuard(IOptions<SecurityOptions> options, TimeProvider clock) : ILoginAttemptGuard
{
    private const int MaxTrackedAccounts = 10_000;
    private static readonly TimeSpan StaleAfter = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, AttemptState> _attempts =
        new(StringComparer.OrdinalIgnoreCase);

    public bool IsLocked(string email, out TimeSpan retryAfter)
    {
        retryAfter = TimeSpan.Zero;

        if (!_attempts.TryGetValue(Normalize(email), out var state))
        {
            return false;
        }

        lock (state)
        {
            if (state.LockedUntil is not { } lockedUntil)
            {
                return false;
            }

            var now = clock.GetUtcNow();
            if (lockedUntil <= now)
            {
                state.LockedUntil = null;
                state.Failures = 0;
                return false;
            }

            retryAfter = lockedUntil - now;
            return true;
        }
    }

    public void RecordFailure(string email)
    {
        PruneIfNeeded();

        var state = _attempts.GetOrAdd(Normalize(email), _ => new AttemptState());
        var security = options.Value;

        lock (state)
        {
            var now = clock.GetUtcNow();
            state.Failures++;
            state.LastSeen = now;

            if (state.Failures >= Math.Max(1, security.MaxFailedAttempts))
            {
                state.LockedUntil = now.AddMinutes(Math.Max(1, security.LockoutMinutes));
                state.Failures = 0;
            }
        }
    }

    public void RecordSuccess(string email) => _attempts.TryRemove(Normalize(email), out _);

    private static string Normalize(string? email) => email?.Trim().ToLowerInvariant() ?? string.Empty;

    /// <summary>Evita que un atacante haga crecer el diccionario con correos inventados.</summary>
    private void PruneIfNeeded()
    {
        if (_attempts.Count < MaxTrackedAccounts)
        {
            return;
        }

        var now = clock.GetUtcNow();

        foreach (var (key, state) in _attempts)
        {
            lock (state)
            {
                if (state.LockedUntil is null && now - state.LastSeen > StaleAfter)
                {
                    _attempts.TryRemove(key, out _);
                }
            }
        }
    }

    private sealed class AttemptState
    {
        public int Failures;
        public DateTimeOffset? LockedUntil;
        public DateTimeOffset LastSeen;
    }
}
