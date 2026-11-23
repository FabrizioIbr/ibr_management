namespace Ibr.Web.Auth;

/// <summary>Códigos de error del flujo OIDC que viajan a <c>/login?error=…</c>.</summary>
public static class OidcErrors
{
    /// <summary>Clave de <c>HttpContext.Items</c> donde el evento de token deja el motivo.</summary>
    public const string ItemKey = "ibr.oidc.error";

    public const string NotRegistered = "not_registered";
    public const string Cancelled = "cancelled";
    public const string WrongTenant = "wrong_tenant";
    public const string AuthError = "auth_error";
}
