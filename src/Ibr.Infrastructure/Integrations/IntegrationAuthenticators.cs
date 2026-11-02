using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Domain.Entities;

namespace Ibr.Infrastructure.Integrations;

/// <summary>Aplica a un <see cref="HttpClient"/> la credencial que corresponde al <c>AuthType</c> de la conexión.</summary>
internal interface IIntegrationAuthenticator
{
    string AuthType { get; }

    Task ApplyAsync(HttpClient client, IntegrationConnection connection, CancellationToken cancellationToken);
}

/// <summary>API pública: no se envía credencial.</summary>
internal sealed class NoAuthenticator : IIntegrationAuthenticator
{
    public string AuthType => IntegrationAuthType.None;

    public Task ApplyAsync(HttpClient client, IntegrationConnection connection, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

/// <summary>Token fijo en el header que indique la conexión (ej. Buk con <c>auth_token</c>).</summary>
internal sealed class ApiKeyHeaderAuthenticator(IConnectionSecretResolver secrets) : IIntegrationAuthenticator
{
    public string AuthType => IntegrationAuthType.ApiKeyHeader;

    public async Task ApplyAsync(HttpClient client, IntegrationConnection connection, CancellationToken cancellationToken)
    {
        var header = connection.AuthHeaderName?.Trim();
        if (string.IsNullOrWhiteSpace(header))
        {
            throw new InvalidOperationException(
                $"La conexión «{connection.ConnectionName}» usa {IntegrationAuthType.ApiKeyHeader} pero no tiene " +
                "«Header del token». Indícalo en Gestión Maestros → Integraciones → Conexiones.");
        }

        var token = await secrets.GetRequiredAsync(connection.ConnectionId, cancellationToken: cancellationToken);
        client.DefaultRequestHeaders.TryAddWithoutValidation(header, token);
    }
}

/// <summary>
/// OAuth 2.0 (Drive, Gmail): canjea el refresh token por un access token y lo manda en
/// <c>Authorization: Bearer</c>. El access token se cachea en memoria hasta poco antes de expirar;
/// nunca se persiste ni se registra.
/// </summary>
internal sealed class OAuth2RefreshTokenAuthenticator(
    IConnectionSecretResolver secrets,
    IHttpClientFactory httpClientFactory,
    IOAuthTokenCache cache,
    TimeProvider clock) : IIntegrationAuthenticator
{
    private const string DefaultTokenEndpoint = "https://oauth2.googleapis.com/token";

    public string AuthType => IntegrationAuthType.OAuth2RefreshToken;

    public async Task ApplyAsync(HttpClient client, IntegrationConnection connection, CancellationToken cancellationToken)
    {
        // La cache serializa la renovación: 10 requests concurrentes = 1 POST al token endpoint.
        var accessToken = await cache.GetOrRenewAsync(
            connection.ConnectionId,
            token => RenewAsync(connection, token),
            cancellationToken);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
    }

    private async Task<OAuthToken> RenewAsync(IntegrationConnection connection, CancellationToken cancellationToken)
    {
        var clientId = await secrets.GetRequiredAsync(connection.ConnectionId, "ClientId", cancellationToken);
        var clientSecret = await secrets.GetRequiredAsync(connection.ConnectionId, "ClientSecret", cancellationToken);
        var refreshToken = await secrets.GetRequiredAsync(connection.ConnectionId, "RefreshToken", cancellationToken);
        // No es secreto: puede vivir en appsettings bajo el mismo prefijo.
        var tokenEndpoint = await secrets.FindAsync(connection.ConnectionId, "TokenEndpoint", cancellationToken)
                            ?? DefaultTokenEndpoint;

        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["refresh_token"] = refreshToken,
                ["grant_type"] = "refresh_token"
            })
        };

        using var tokenClient = httpClientFactory.CreateClient(IntegrationClientFactory.ClientName);
        using var response = await tokenClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // Solo el código HTTP: el cuerpo puede traer detalles de la credencial.
            throw new InvalidOperationException(
                $"El proveedor rechazó la renovación del token de «{connection.ConnectionName}» " +
                $"(HTTP {(int)response.StatusCode}). Revisa las claves ClientId, ClientSecret y RefreshToken.");
        }

        var payload = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken)
            ?? throw new InvalidOperationException($"La renovación del token de «{connection.ConnectionName}» devolvió una respuesta vacía.");

        if (string.IsNullOrWhiteSpace(payload.AccessToken))
        {
            throw new InvalidOperationException($"La renovación del token de «{connection.ConnectionName}» no devolvió access_token.");
        }

        // Margen de 60 s para no usar un token que expira en pleno request.
        var expiresAt = clock.GetUtcNow().AddSeconds(Math.Max(30, payload.ExpiresIn - 60));
        return new OAuthToken(payload.AccessToken, expiresAt);
    }

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; init; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; init; }
    }
}
