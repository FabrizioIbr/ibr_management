namespace Ibr.Application.Auth;

/// <summary>Datos no secretos del registro de aplicación de Microsoft Entra ID.</summary>
public sealed class EntraOptions
{
    public const string SectionName = "Auth:EntraId";

    /// <summary>
    /// Autoridad multinquilino de Microsoft: acepta cuentas de cualquier organización, pero no
    /// cuentas personales. Se usa cuando la aplicación atiende más de un directorio.
    /// </summary>
    public const string OrganizationsTenant = "organizations";

    /// <summary>Base del proveedor; el tenant se concatena delante del <c>/v2.0</c>.</summary>
    public string Instance { get; set; } = "https://login.microsoftonline.com/";

    /// <summary>Directory (tenant) ID principal. Su <c>tid</c> siempre se acepta.</summary>
    public string TenantId { get; set; } = string.Empty;

    /// <summary>
    /// Directorios adicionales que comparten el mismo App registration multinquilino. Se aceptan
    /// además de <see cref="TenantId"/> y el emisor se valida contra cada uno. Vacío = solo el
    /// inquilino principal.
    /// </summary>
    public string[] AdditionalTenants { get; set; } = [];

    /// <summary>Application (client) ID.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>Secreto del cliente. Vive en User Secrets (o Key Vault), nunca en appsettings.</summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>Ruta local que Entra ID llama al volver; debe coincidir con el Redirect URI registrado.</summary>
    public string CallbackPath { get; set; } = "/signin-microsoft";

    /// <summary>
    /// Origen público con el que se construye el Redirect URI: esquema + host, sin barra final
    /// (por ejemplo <c>https://xfrlz6gv-5231.brs.devtunnels.ms</c>). Vacío = se usa el host de la
    /// petición, ya corregido por X-Forwarded-Proto/Host. Solo se aplica cuando la petición no
    /// llegó por localhost: si el túnel está apagado y se entra directo por localhost, se usa ese
    /// host. Útil cuando el túnel o el dominio de producción cambian y no se quiere depender de
    /// las cabeceras.
    /// </summary>
    public string? PublicOrigin { get; set; }

    /// <summary>Scopes OIDC. No hace falta ningún permiso de Microsoft Graph para iniciar sesión.</summary>
    public string Scopes { get; set; } = "openid profile email";

    /// <summary>Inquilinos aceptados: el principal más los adicionales, sin vacíos ni repetidos.</summary>
    public IReadOnlyList<string> AllowedTenants
    {
        get
        {
            var tenants = new List<string>();
            AddTenant(tenants, TenantId);

            foreach (var tenant in AdditionalTenants)
            {
                AddTenant(tenants, tenant);
            }

            return tenants;
        }
    }

    /// <summary>
    /// Más de un inquilino obliga a la autoridad <c>organizations</c>; el App registration debe
    /// estar marcado como multinquilino y aprovisionado (consentimiento) en cada directorio.
    /// </summary>
    public bool IsMultiTenant => AllowedTenants.Count > 1;

    /// <summary>Segmento de la autoridad: el inquilino concreto o <c>organizations</c>.</summary>
    public string AuthorityTenant =>
        IsMultiTenant ? OrganizationsTenant : AllowedTenants.FirstOrDefault() ?? OrganizationsTenant;

    public string Authority => $"{Instance.TrimEnd('/')}/{AuthorityTenant}/v2.0";

    /// <summary>Indica si el <c>tid</c> del token pertenece a alguno de los directorios permitidos.</summary>
    public bool IsTenantAllowed(string? tenantId) =>
        !string.IsNullOrWhiteSpace(tenantId)
        && AllowedTenants.Contains(tenantId.Trim(), StringComparer.OrdinalIgnoreCase);

    public bool IsConfigured =>
        AllowedTenants.Count > 0 && !string.IsNullOrWhiteSpace(ClientId);

    private static void AddTenant(List<string> tenants, string? tenantId)
    {
        var value = tenantId?.Trim();
        if (string.IsNullOrEmpty(value)
            || tenants.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        tenants.Add(value);
    }
}
