namespace Ibr.Application.Mail;

/// <summary>
/// Datos de la aplicación de Microsoft Entra ID usada para enviar correo con Microsoft Graph
/// mediante client credentials. El secreto nunca vive en <c>appsettings</c>: se resuelve de
/// variables de entorno, User Secrets o Key Vault.
/// </summary>
public sealed class MailOptions
{
    public const string SectionName = "Mail";

    public const string GraphScope = "https://graph.microsoft.com/.default";

    /// <summary>Directory (tenant) ID del directorio que contiene el App registration.</summary>
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Application (client) ID.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>Secreto del cliente. Solo en variables de entorno, User Secrets o Key Vault.</summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>Buzón remitente habilitado por RBAC for Applications (por ejemplo portal-management@ibr.com.pe).</summary>
    public string Sender { get; set; } = string.Empty;

    /// <summary>Nombre visible del remitente.</summary>
    public string SenderDisplayName { get; set; } = "Portal IBR";

    /// <summary>Tiempo máximo de espera de un intento HTTP contra Graph.</summary>
    public int HttpTimeoutSeconds { get; set; } = 30;

    /// <summary>Segundos de margen antes del vencimiento real del token para renovarlo.</summary>
    public int TokenRenewalMarginSeconds { get; set; } = 300;

    public string TokenEndpoint =>
        $"https://login.microsoftonline.com/{TenantId.Trim()}/oauth2/v2.0/token";

    public string SendMailEndpoint =>
        $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(Sender.Trim())}/sendMail";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(TenantId)
        && !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(ClientSecret)
        && !string.IsNullOrWhiteSpace(Sender);
}
