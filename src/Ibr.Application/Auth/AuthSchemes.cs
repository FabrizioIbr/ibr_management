namespace Ibr.Application.Auth;

/// <summary>Nombres de los esquemas de autenticación que usa la aplicación.</summary>
public static class AuthSchemes
{
    /// <summary>
    /// Esquema OIDC de Microsoft. Coincide con <c>OpenIdConnectDefaults.AuthenticationScheme</c>;
    /// se declara aquí para que Ibr.Api no dependa del paquete de OpenID Connect.
    /// </summary>
    public const string Entra = "OpenIdConnect";
}
