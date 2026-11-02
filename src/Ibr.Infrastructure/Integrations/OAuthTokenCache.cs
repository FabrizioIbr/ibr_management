using System.Collections.Concurrent;
using Ibr.Application.Integrations;

namespace Ibr.Infrastructure.Integrations;

/// <summary>
/// Singleton inyectable (ya no estado <c>static</c>): el diccionario y los candados son de
/// instancia, así las pruebas quedan aisladas. Un <see cref="SemaphoreSlim"/> por conexión evita
/// que N requests concurrentes disparen N renovaciones contra el proveedor.
/// </summary>
internal sealed class OAuthTokenCache(TimeProvider clock) : IOAuthTokenCache, IDisposable
{
    private readonly ConcurrentDictionary<int, OAuthToken> _tokens = new();
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _gates = new();

    public async Task<string> GetOrRenewAsync(
        int connectionId,
        Func<CancellationToken, Task<OAuthToken>> renew,
        CancellationToken cancellationToken = default)
    {
        if (TryGetValid(connectionId, out var cached)) return cached;

        var gate = _gates.GetOrAdd(connectionId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            // Otro request pudo renovarlo mientras esperábamos el candado.
            if (TryGetValid(connectionId, out cached)) return cached;

            var token = await renew(cancellationToken);
            _tokens[connectionId] = token;
            return token.AccessToken;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Forget(int connectionId) => _tokens.TryRemove(connectionId, out _);

    private bool TryGetValid(int connectionId, out string accessToken)
    {
        if (_tokens.TryGetValue(connectionId, out var token) && token.ExpiresAt > clock.GetUtcNow())
        {
            accessToken = token.AccessToken;
            return true;
        }

        accessToken = string.Empty;
        return false;
    }

    public void Dispose()
    {
        foreach (var gate in _gates.Values) gate.Dispose();
        _gates.Clear();
        _tokens.Clear();
    }
}
