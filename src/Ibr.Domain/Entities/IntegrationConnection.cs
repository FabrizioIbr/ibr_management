namespace Ibr.Domain.Entities;

/// <summary>
/// Proveedores conocidos. <see cref="IntegrationConnection.Provider"/> es texto libre:
/// estas constantes existen para no repetir literales en código, no para limitar la tabla.
/// </summary>
public static class IntegrationProvider
{
    public const string Buk = "Buk";
    public const string GoogleDrive = "GoogleDrive";
    public const string Gmail = "Gmail";

    /// <summary>Procesos internos (sin API externa): indicadores, mantenimiento. Se ejecutan con <c>AuthType = None</c>.</summary>
    public const string Internal = "Internal";
}

/// <summary>
/// Cómo se autentica una conexión. Determina qué secretos se resuelven y qué header se envía.
/// </summary>
public static class IntegrationAuthType
{
    /// <summary>Token fijo en un header propio (ej. Buk con <c>auth_token</c>).</summary>
    public const string ApiKeyHeader = "ApiKeyHeader";

    /// <summary>OAuth 2.0: se canjea un refresh token por un access token y va en <c>Authorization: Bearer</c>.</summary>
    public const string OAuth2RefreshToken = "OAuth2RefreshToken";

    /// <summary>API pública: no se envía credencial.</summary>
    public const string None = "None";

    public static readonly string[] All = [ApiKeyHeader, OAuth2RefreshToken, None];
}

/// <summary>
/// Sistema externo con el que se sincroniza (ej. Buk). Guarda a dónde apuntar y
/// el <b>nombre</b> de la clave del token, nunca el token: ese vive en User Secrets / Key Vault.
/// </summary>
public class IntegrationConnection
{
    public int ConnectionId { get; set; }

    /// <summary>Nombre visible y único, ej. "Buk Principal".</summary>
    public string ConnectionName { get; set; } = null!;

    /// <summary>Proveedor que resuelve el cliente en código, ej. "Buk".</summary>
    public string Provider { get; set; } = null!;

    public string BaseUrl { get; set; } = null!;

    /// <summary>Header por el que viaja el token. Solo se usa con <see cref="IntegrationAuthType.ApiKeyHeader"/>.</summary>
    public string? AuthHeaderName { get; set; }

    /// <summary>Uno de <see cref="IntegrationAuthType"/>. Por defecto token fijo en un header.</summary>
    public string AuthType { get; set; } = IntegrationAuthType.ApiKeyHeader;

    /// <summary>
    /// Clave de configuración del secreto principal, ej. <c>Integrations:Buk:Main:Token</c>.
    /// Guarda el <b>nombre</b> de la clave, nunca el valor. Los secretos hermanos de OAuth se
    /// resuelven reemplazando el último segmento (<c>…:ClientId</c>, <c>…:RefreshToken</c>).
    /// </summary>
    public string SecretKey { get; set; } = null!;

    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    public ICollection<IntegrationEndpoint> Endpoints { get; set; } = new List<IntegrationEndpoint>();
}
