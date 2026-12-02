namespace Ibr.Application.Zoho;

/// <summary>Access token vigente, su vencimiento y los scopes que concedió Zoho.</summary>
public sealed record ZohoAccessToken(string AccessToken, DateTimeOffset ExpiresAt, string? Scope);

/// <summary>
/// Obtiene el access token de Zoho con <c>grant_type=refresh_token</c>. El token vive en memoria
/// y se renueva con margen; varias llamadas concurrentes comparten la misma renovación.
/// </summary>
public interface IZohoAuthService
{
    /// <summary>Devuelve el token vigente, renovándolo si hace falta.</summary>
    Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);

    /// <summary>Igual que <see cref="GetAccessTokenAsync"/>, pero incluye vencimiento y scopes.</summary>
    Task<ZohoAccessToken> GetTokenAsync(CancellationToken cancellationToken = default);
}

/// <summary>La configuración de Zoho está incompleta.</summary>
public sealed class ZohoConfigurationException(string message) : InvalidOperationException(message);

/// <summary>Zoho rechazó la renovación del token o la respuesta no trajo un access token.</summary>
public sealed class ZohoAuthenticationException(string message) : InvalidOperationException(message);
