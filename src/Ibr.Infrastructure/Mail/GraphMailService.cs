using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ibr.Application.Mail;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Mail;

/// <summary>
/// Cliente de Microsoft Graph para enviar correo con client credentials. El token de aplicación se
/// guarda en memoria y se renueva con margen: varios envíos concurrentes producen una sola llamada
/// al endpoint de token. Nunca se registra el secreto ni el token.
/// </summary>
internal sealed class GraphMailService : IMailService
{
    public const string ClientName = "GraphMail";

    private const int MaxAttempts = 4;
    private const int DefaultTokenLifetimeSeconds = 3600;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        // Graph rechaza (400 RequestBodyRead) las colecciones opcionales enviadas como null.
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly MailOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<GraphMailService> _logger;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);

    private CachedToken? _cachedToken;

    public GraphMailService(
        IHttpClientFactory httpClientFactory,
        MailOptions options,
        TimeProvider clock,
        ILogger<GraphMailService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _clock = clock;
        _logger = logger;
    }

    public async Task SendAsync(MailRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        EnsureConfigured();

        var payload = BuildPayload(request);
        var delay = TimeSpan.Zero;

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }

            var accessToken = await GetAccessTokenAsync(cancellationToken);
            var client = _httpClientFactory.CreateClient(ClientName);

            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, _options.SendMailEndpoint)
            {
                Content = JsonContent.Create(payload, options: JsonOptions)
            };
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            using var response = await client.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                _logger.LogInformation(
                    "Correo aceptado por Microsoft Graph. Remitente {Sender}, destinatarios {Recipients}, intentos {Attempts}.",
                    _options.Sender,
                    request.To.Count,
                    attempt);
                return;
            }

            var errorCode = await ReadErrorCodeAsync(response, cancellationToken);

            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    InvalidateToken();
                    _logger.LogError(
                        "Microsoft Graph rechazó la autenticación (HTTP 401, código {ErrorCode}).",
                        errorCode ?? "sin código");
                    throw new MailAuthenticationException(
                        "Microsoft Graph rechazó las credenciales (HTTP 401). Revisa TENANT_ID, CLIENT_ID y " +
                        "CLIENT_SECRET: el secreto debe pertenecer al App registration del tenant indicado.");

                case HttpStatusCode.Forbidden:
                    if (!IsAccessDenied(errorCode))
                    {
                        throw new MailDeliveryException(
                            $"Microsoft Graph respondió 403 ({errorCode ?? "sin código"}). Revisa el permiso " +
                            "Mail.Send y la restricción RBAC del buzón remitente.", 403);
                    }

                    if (attempt == MaxAttempts)
                    {
                        throw new MailDeliveryException(
                            $"Microsoft Graph sigue respondiendo 403 ErrorAccessDenied después de {MaxAttempts} " +
                            $"intentos. El RBAC for Applications puede tardar en propagarse; verifica que " +
                            $"{_options.Sender} tenga Mail.Send habilitado y reintenta más tarde.", 403);
                    }

                    delay = RetryAfter(response, _clock) ?? TimeSpan.FromSeconds(5 * attempt);
                    _logger.LogWarning(
                        "Microsoft Graph devolvió 403 ErrorAccessDenied. Reintento {Attempt}/{MaxAttempts} en {Seconds} s.",
                        attempt + 1,
                        MaxAttempts,
                        (int)delay.TotalSeconds);
                    break;

                case HttpStatusCode.TooManyRequests:
                case HttpStatusCode.ServiceUnavailable:
                    if (attempt == MaxAttempts)
                    {
                        throw new MailDeliveryException(
                            $"Microsoft Graph sigue respondiendo HTTP {(int)response.StatusCode} después de " +
                            $"{MaxAttempts} intentos.", (int)response.StatusCode);
                    }

                    delay = RetryAfter(response, _clock)
                            ?? TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, attempt - 1)));
                    _logger.LogWarning(
                        "Microsoft Graph respondió HTTP {Status}. Reintento {Attempt}/{MaxAttempts} en {Seconds} s.",
                        (int)response.StatusCode,
                        attempt + 1,
                        MaxAttempts,
                        (int)delay.TotalSeconds);
                    break;

                default:
                    var errorDetail = await ReadErrorMessageAsync(response, cancellationToken);
                    _logger.LogError(
                        "Microsoft Graph rechazó el envío. HTTP {Status}, código {ErrorCode}.",
                        (int)response.StatusCode,
                        errorCode ?? "sin código");
                    throw new MailDeliveryException(
                        $"Microsoft Graph rechazó el envío (HTTP {(int)response.StatusCode}" +
                        (string.IsNullOrWhiteSpace(errorCode) ? ")" : $", {errorCode})") +
                        (string.IsNullOrWhiteSpace(errorDetail) ? "." : $": {errorDetail}"),
                        (int)response.StatusCode);
            }
        }
    }

    private async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        if (_cachedToken is { } cached && cached.ExpiresAt > now)
        {
            return cached.AccessToken;
        }

        await _tokenGate.WaitAsync(cancellationToken);
        try
        {
            // Otro envío pudo renovarlo mientras esperábamos el candado.
            now = _clock.GetUtcNow();
            if (_cachedToken is { } renewed && renewed.ExpiresAt > now)
            {
                return renewed.AccessToken;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, _options.TokenEndpoint)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = _options.ClientId.Trim(),
                    ["client_secret"] = _options.ClientSecret,
                    ["scope"] = MailOptions.GraphScope,
                    ["grant_type"] = "client_credentials"
                })
            };

            var client = _httpClientFactory.CreateClient(ClientName);
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var errorCode = await ReadErrorCodeAsync(response, cancellationToken);
                _logger.LogError(
                    "No se pudo obtener token para {Sender}. HTTP {Status}, código {ErrorCode}.",
                    _options.Sender,
                    (int)response.StatusCode,
                    errorCode ?? "sin código");

                throw new MailAuthenticationException(
                    $"No se pudo obtener un token de Microsoft Graph (HTTP {(int)response.StatusCode}). " +
                    "Revisa TENANT_ID, CLIENT_ID y CLIENT_SECRET.");
            }

            var payload = await response.Content.ReadFromJsonAsync<TokenResponse>(JsonOptions, cancellationToken)
                ?? throw new MailAuthenticationException(
                    "El endpoint de token de Microsoft devolvió una respuesta vacía.");

            if (string.IsNullOrWhiteSpace(payload.AccessToken))
            {
                throw new MailAuthenticationException(
                    "El endpoint de token de Microsoft no devolvió access_token.");
            }

            var lifetime = payload.ExpiresIn > 0 ? payload.ExpiresIn : DefaultTokenLifetimeSeconds;
            var margin = Math.Max(30, _options.TokenRenewalMarginSeconds);
            var renewAfter = Math.Max(60, lifetime - margin);
            var expiresAt = _clock.GetUtcNow().AddSeconds(renewAfter);

            _cachedToken = new CachedToken(payload.AccessToken, expiresAt);
            return payload.AccessToken;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private void InvalidateToken() => _cachedToken = null;

    private void EnsureConfigured()
    {
        if (!_options.IsConfigured)
        {
            throw new MailConfigurationException(
                "Falta la configuración de correo. Define TENANT_ID, CLIENT_ID, CLIENT_SECRET y MAIL_SENDER " +
                "(variables de entorno, User Secrets o Key Vault).");
        }
    }

    private static void Validate(MailRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.To is null || request.To.Count == 0 || request.To.All(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("El correo debe tener al menos un destinatario en 'To'.", nameof(request));
        }

        ArgumentNullException.ThrowIfNull(request.Subject);
        ArgumentNullException.ThrowIfNull(request.Body);
    }

    private GraphSendMailEnvelope BuildPayload(MailRequest request)
    {
        var message = new GraphMessage
        {
            Subject = request.Subject,
            Body = new GraphBody
            {
                ContentType = request.IsHtml ? "HTML" : "Text",
                Content = request.Body
            },
            ToRecipients = Recipients(request.To)
        };

        if (request.Cc is { Count: > 0 })
        {
            message.CcRecipients = Recipients(request.Cc);
        }

        if (request.Bcc is { Count: > 0 })
        {
            message.BccRecipients = Recipients(request.Bcc);
        }

        if (request.Attachments is { Count: > 0 })
        {
            message.Attachments = request.Attachments
                .Select(attachment => new GraphAttachment
                {
                    Name = attachment.FileName,
                    ContentType = attachment.ContentType,
                    ContentBytes = Convert.ToBase64String(attachment.Content),
                    ContentId = attachment.ContentId,
                    IsInline = attachment.IsInline
                })
                .ToList();
        }

        return new GraphSendMailEnvelope
        {
            Message = message,
            SaveToSentItems = true
        };
    }

    private static List<GraphRecipient> Recipients(IEnumerable<string> addresses) =>
        addresses
            .Where(address => !string.IsNullOrWhiteSpace(address))
            .Select(address => new GraphRecipient
            {
                EmailAddress = new GraphEmailAddress { Address = address.Trim() }
            })
            .ToList();

    private static bool IsAccessDenied(string? errorCode) =>
        string.IsNullOrWhiteSpace(errorCode)
        || string.Equals(errorCode, "ErrorAccessDenied", StringComparison.OrdinalIgnoreCase);

    private static TimeSpan? RetryAfter(HttpResponseMessage response, TimeProvider clock)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (retryAfter?.Date is { } date)
        {
            var wait = date - clock.GetUtcNow();
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }

    private static async Task<string?> ReadErrorCodeAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(content)) return null;

            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("error", out var error))
            {
                return null;
            }

            // Envío: error es un objeto con code. Token: error es una cadena (invalid_client).
            if (error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.String)
            {
                return code.GetString();
            }

            return error.ValueKind == JsonValueKind.String ? error.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Mensaje de error de Graph, recortado. Nunca contiene el token ni el secreto.</summary>
    private static async Task<string?> ReadErrorMessageAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(content)) return null;

            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("error", out var error)
                || error.ValueKind != JsonValueKind.Object
                || !error.TryGetProperty("message", out var message)
                || message.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var text = (message.GetString() ?? string.Empty).ReplaceLineEndings(" ").Trim();
            return text.Length <= 400 ? text : text[..400];
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record CachedToken(string AccessToken, DateTimeOffset ExpiresAt);

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; init; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; init; }
    }

    private sealed class GraphSendMailEnvelope
    {
        public GraphMessage Message { get; init; } = new();

        public bool SaveToSentItems { get; init; }
    }

    private sealed class GraphMessage
    {
        public string Subject { get; init; } = string.Empty;

        public GraphBody Body { get; init; } = new();

        public List<GraphRecipient> ToRecipients { get; init; } = [];

        public List<GraphRecipient>? CcRecipients { get; set; }

        public List<GraphRecipient>? BccRecipients { get; set; }

        public List<GraphAttachment>? Attachments { get; set; }
    }

    private sealed class GraphBody
    {
        public string ContentType { get; init; } = "Text";

        public string Content { get; init; } = string.Empty;
    }

    private sealed class GraphRecipient
    {
        public GraphEmailAddress EmailAddress { get; init; } = new();
    }

    private sealed class GraphEmailAddress
    {
        public string Address { get; init; } = string.Empty;
    }

    private sealed class GraphAttachment
    {
        [JsonPropertyName("@odata.type")]
        public string OdataType { get; init; } = "#microsoft.graph.fileAttachment";

        public string Name { get; init; } = string.Empty;

        public string ContentType { get; init; } = "application/octet-stream";

        public string ContentBytes { get; init; } = string.Empty;

        public string? ContentId { get; init; }

        public bool IsInline { get; init; }
    }
}
