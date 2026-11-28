namespace Ibr.Application.Zoho;

/// <summary>
/// Configuración de la integración con Zoho CRM. El <c>ClientSecret</c> y el
/// <c>RefreshToken</c> nunca viven en <c>appsettings</c>: se resuelven desde User Secrets,
/// variables de entorno o Key Vault.
/// </summary>
public sealed class ZohoOptions
{
    public const string SectionName = "Zoho";

    /// <summary>Nombre del HttpClient registrado para Zoho.</summary>
    public const string HttpClientName = "Zoho";

    /// <summary>Client ID de la Self Client de Zoho. No es secreto.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>Solo en User Secrets / Key Vault.</summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>Solo en User Secrets / Key Vault.</summary>
    public string RefreshToken { get; set; } = string.Empty;

    /// <summary>Servidor de cuentas del data center, por ejemplo https://accounts.zoho.com.</summary>
    public string AccountsUrl { get; set; } = "https://accounts.zoho.com";

    /// <summary>Dominio de la API CRM, por ejemplo https://www.zohoapis.com.</summary>
    public string ApiDomain { get; set; } = "https://www.zohoapis.com";

    /// <summary>Versión de la API CRM. Se fija deliberadamente; no se cambia sola.</summary>
    public string ApiVersion { get; set; } = "v8";

    /// <summary>Minutos de margen para renovar el access token antes de su vencimiento real.</summary>
    public int TokenRenewalMarginMinutes { get; set; } = 5;

    public int HttpTimeoutSeconds { get; set; } = 30;

    /// <summary>Nombre lógico → API name del módulo, por ejemplo TrasladoActivos → SOLICITUD_FINANZAS.</summary>
    public Dictionary<string, string> Modules { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(ClientSecret)
        && !string.IsNullOrWhiteSpace(RefreshToken)
        && !string.IsNullOrWhiteSpace(AccountsUrl);

    public string TokenEndpoint => $"{TrimUrl(AccountsUrl)}/oauth/v2/token";

    public string CrmBaseUrl => $"{TrimUrl(ApiDomain)}/crm/{ApiVersion.Trim()}";

    public string? ModuleApiName(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;

        foreach (var (name, apiName) in Modules)
        {
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(apiName))
            {
                return apiName.Trim();
            }
        }

        return null;
    }

    private static string TrimUrl(string value) => value.Trim().TrimEnd('/');
}
