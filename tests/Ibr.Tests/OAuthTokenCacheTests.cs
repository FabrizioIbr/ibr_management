using System.Net;
using System.Text;
using Ibr.Application.Integrations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Integrations;

namespace Ibr.Tests;

/// <summary>
/// Contrato de la cache de access tokens: una conexión nunca usa el token de otra, olvidar
/// fuerza una renovación y la concurrencia no multiplica las llamadas al proveedor.
/// </summary>
public sealed class OAuthTokenCacheTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Two_connections_with_different_refresh_tokens_do_not_mix()
    {
        var handler = new CountingTokenHandler();
        var (authenticator, _) = Build(handler);

        var first = await ApplyAsync(authenticator, Connection(1, "Integrations:Gmail:Uno:Token"));
        var second = await ApplyAsync(authenticator, Connection(2, "Integrations:Gmail:Dos:Token"));

        // El handler devuelve un access token derivado del refresh token que recibe.
        Assert.Equal("access-para-refresh-1", first);
        Assert.Equal("access-para-refresh-2", second);
        Assert.Equal(2, handler.Calls);

        // Repetir no vuelve a pedir: cada conexión conserva el suyo.
        Assert.Equal("access-para-refresh-1", await ApplyAsync(authenticator, Connection(1, "Integrations:Gmail:Uno:Token")));
        Assert.Equal("access-para-refresh-2", await ApplyAsync(authenticator, Connection(2, "Integrations:Gmail:Dos:Token")));
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Forget_forces_a_new_request_for_that_connection_only()
    {
        var handler = new CountingTokenHandler();
        var (authenticator, cache) = Build(handler);

        await ApplyAsync(authenticator, Connection(1, "Integrations:Gmail:Uno:Token"));
        await ApplyAsync(authenticator, Connection(2, "Integrations:Gmail:Dos:Token"));
        Assert.Equal(2, handler.Calls);

        cache.Forget(1);

        await ApplyAsync(authenticator, Connection(1, "Integrations:Gmail:Uno:Token"));
        Assert.Equal(3, handler.Calls);

        // La conexión 2 sigue cacheada: olvidar es por conexión.
        await ApplyAsync(authenticator, Connection(2, "Integrations:Gmail:Dos:Token"));
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task Ten_concurrent_requests_cause_a_single_post_to_the_token_endpoint()
    {
        // El handler se bloquea hasta que las 10 tareas estén en vuelo: sin candado, todas renovarían.
        var gate = new SemaphoreSlim(0, 1);
        var handler = new CountingTokenHandler(waitFor: gate);
        var (authenticator, _) = Build(handler);

        var connection = Connection(7, "Integrations:Gmail:Siete:Token");
        var requests = Enumerable.Range(0, 10)
            .Select(_ => Task.Run(() => ApplyAsync(authenticator, connection)))
            .ToArray();

        gate.Release();
        var tokens = await Task.WhenAll(requests);

        Assert.Equal(1, handler.Calls);
        Assert.All(tokens, token => Assert.Equal("access-para-refresh-7", token));
    }

    private static async Task<string?> ApplyAsync(OAuth2RefreshTokenAuthenticator authenticator, IntegrationConnection connection)
    {
        using var client = new HttpClient();
        await authenticator.ApplyAsync(client, connection, CancellationToken.None);
        return client.DefaultRequestHeaders.Authorization?.Parameter;
    }

    private static (OAuth2RefreshTokenAuthenticator Authenticator, IOAuthTokenCache Cache) Build(CountingTokenHandler handler)
    {
        var clock = new FixedClock(Now);
        var cache = new OAuthTokenCache(clock);
        var authenticator = new OAuth2RefreshTokenAuthenticator(
            new StubSecretResolver(), new StubHttpClientFactory(handler), cache, clock);

        return (authenticator, cache);
    }

    private static IntegrationConnection Connection(int id, string secretKey) => new()
    {
        ConnectionId = id,
        ConnectionName = $"Gmail {id}",
        Provider = IntegrationProvider.Gmail,
        BaseUrl = "https://gmail.googleapis.com/gmail/v1/",
        AuthType = IntegrationAuthType.OAuth2RefreshToken,
        SecretKey = secretKey
    };

    /// <summary>Devuelve secretos derivados del id de la conexión, sin tocar BD ni configuración.</summary>
    private sealed class StubSecretResolver : IConnectionSecretResolver
    {
        public Task<string> GetRequiredAsync(int connectionId, string? suffix = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(suffix switch
            {
                "RefreshToken" => $"refresh-{connectionId}",
                "ClientId" => $"client-{connectionId}",
                "ClientSecret" => $"secret-{connectionId}",
                _ => $"token-{connectionId}"
            });

        public Task<string?> FindAsync(int connectionId, string? suffix = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(suffix == "TokenEndpoint" ? "https://oauth2.test/token" : null);

        public Task<ConnectionSecretStatus> GetStatusAsync(int connectionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ConnectionSecretStatus(connectionId, "stub", true));

        public Task<IReadOnlyDictionary<int, ConnectionSecretStatus>> GetAllStatusesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<int, ConnectionSecretStatus>>(new Dictionary<int, ConnectionSecretStatus>());
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>Cuenta los POST al token endpoint y responde un access token derivado del refresh token recibido.</summary>
    private sealed class CountingTokenHandler(SemaphoreSlim? waitFor = null) : HttpMessageHandler
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (waitFor is not null)
            {
                await waitFor.WaitAsync(cancellationToken);
                waitFor.Release();
            }

            Interlocked.Increment(ref _calls);

            var form = await request.Content!.ReadAsStringAsync(cancellationToken);
            var refresh = form.Split('&')
                .Select(pair => pair.Split('='))
                .First(pair => pair[0] == "refresh_token")[1];

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $"{{\"access_token\":\"access-para-{refresh}\",\"expires_in\":3600}}",
                    Encoding.UTF8,
                    "application/json")
            };
        }
    }
}
