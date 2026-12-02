namespace Ibr.Web.External;

/// <summary>
/// Contrato de autenticación compartido por los portales externos. Cada portal mantiene sus
/// propios servicios, rutas y reglas; aquí solo viven el esquema, la cookie y los nombres de claims.
/// </summary>
public static class ExternalPortalAuth
{
    public const string Scheme = "ExternalPortal";
    public const string CookieName = "ExternalPortalCookies";
    public const string CookiePath = "/externo";
    public const string PortalClaim = "external_portal";
    public const string AccessClaim = "external_access";
    public const string ResourceClaim = "external_resource";
}
