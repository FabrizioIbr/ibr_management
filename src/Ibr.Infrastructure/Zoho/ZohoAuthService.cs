using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ibr.Application.Zoho;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Zoho;

/// <summary>
/// Canjea el refresh token por un access token contra <c>{AccountsUrl}/oauth/v2/token</c>.
/// El token se guarda en memoria y se renueva unos minutos antes de vencer. Zoho limita a
/// 10 access tokens por refresh token cada 10 minutos: el candado asegura una sola renovación
/// concurrente y el margen evita pedir uno por llamada.
/// </summary>
internal sealed class ZohoAuthService(
    IHttpClientFactory httpClientFactory,
    IOptions<ZohoOptions> options,
    TimeProvider clock,
    ILogger<ZohoAuthService> logger) : IZohoAuthService, IDisposable
{
    private const int DefaultTokenLifetimeSeconds = 3600;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private ZohoAccessToken? _cachedToken;

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        (await GetTokenAsync(cancellationToken)).AccessToken;

    public async Task<ZohoAccessToken> GetTokenAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        if (_cachedToken is { } cached && cached.ExpiresAt > now) return cached;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            now = clock.GetUtcNow();
            if (_cachedToken is { } renewed && renewed.ExpiresAt > now) return renewed;

            var token = await RenewAsync(cancellationToken);
            _cachedToken = token;
            return token;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ZohoAccessToken> RenewAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        EnsureConfigured(settings);

        using var request = new HttpRequestMessage(HttpMethod.Post, settings.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = settings.ClientId.Trim(),
                ["client_secret"] = settings.ClientSecret,
                ["refresh_token"] = settings.RefreshToken,
                ["grant_type"] = "refresh_token"
            })
        };

        var client = httpClientFactory.CreateClient(ZohoOptions.HttpClientName);
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadErrorAsync(response, cancellationToken);
            logger.LogError(
                "Zoho rechazó la renovación del token. HTTP {Status}, código {ErrorCode}.",
                (int)response.StatusCode,
                error ?? "sin código");

            throw new ZohoAuthenticationException(
                $"Zoho rechazó la renovación del token (HTTP {(int)response.StatusCode}" +
                (string.IsNullOrWhiteSpace(error) ? ")." : $", {error}).") +
                " Revisa Zoho:ClientId, Zoho:ClientSecret y Zoho:RefreshToken.");
        }

        var payload = await response.Content.ReadFromJsonAsync<TokenResponse>(JsonOptions, cancellationToken)
            ?? throw new ZohoAuthenticationException(
                "El endpoint de token de Zoho devolvió una respuesta vacía.");

        if (string.IsNullOrWhiteSpace(payload.AccessToken))
        {
            throw new ZohoAuthenticationException(
                "El endpoint de token de Zoho no devolvió access_token.");
        }

        var lifetime = payload.ExpiresIn > 0 ? payload.ExpiresIn : DefaultTokenLifetimeSeconds;
        var marginSeconds = Math.Max(30, settings.TokenRenewalMarginMinutes * 60);
        var renewAfterSeconds = Math.Max(60, lifetime - marginSeconds);
        var expiresAt = clock.GetUtcNow().AddSeconds(renewAfterSeconds);

        logger.LogInformation(
            "Access token de Zoho renovado. Vigente hasta {ExpiresAt:O}; scopes: {Scopes}.",
            expiresAt,
            string.IsNullOrWhiteSpace(payload.Scope) ? "no informados" : payload.Scope);

        return new ZohoAccessToken(payload.AccessToken, expiresAt, payload.Scope);
    }

    private static void EnsureConfigured(ZohoOptions settings)
    {
        if (!settings.IsConfigured)
        {
            throw new ZohoConfigurationException(
                "Falta la configuración de Zoho. Define Zoho:ClientId, Zoho:ClientSecret y " +
                "Zoho:RefreshToken (User Secrets, variables de entorno o Key Vault).");
        }
    }

    private static async Task<string?> ReadErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(content)) return null;

            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;

            if (document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String)
            {
                return error.GetString();
            }

            if (document.RootElement.TryGetProperty("error_code", out var errorCode)
                && errorCode.ValueKind == JsonValueKind.String)
            {
                return errorCode.GetString();
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Dispose() => _gate.Dispose();

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; init; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; init; }

        [JsonPropertyName("scope")]
        public string? Scope { get; init; }
    }
}

