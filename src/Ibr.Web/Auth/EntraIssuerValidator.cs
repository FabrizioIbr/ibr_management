using Ibr.Application.Auth;
using Microsoft.IdentityModel.Tokens;

namespace Ibr.Web.Auth;

/// <summary>
/// Valida el emisor del <c>id_token</c> contra los inquilinos permitidos. Con un solo directorio
/// la autoridad es la del inquilino y el emisor coincide con el del documento de descubrimiento;
/// con varios la autoridad es <c>organizations</c> y el documento publica la plantilla
/// <c>{tenantid}</c>, así que la comparación se hace aquí contra cada tenant configurado.
/// </summary>
public static class EntraIssuerValidator
{
    /// <summary>Emisor esperado para un inquilino en el endpoint v2.0.</summary>
    public static string IssuerFor(string instance, string tenantId) =>
        $"{instance.TrimEnd('/')}/{tenantId.Trim()}/v2.0";

    /// <summary>
    /// Devuelve el emisor cuando coincide exactamente con el de un inquilino permitido. Cualquier
    /// otro valor (otra organización, cuenta personal o emisor malformado) rompe la validación.
    /// </summary>
    public static string Validate(
        string? issuer,
        EntraOptions options,
        SecurityToken? token = null,
        TokenValidationParameters? parameters = null)
    {
        _ = token;
        _ = parameters;

        if (!string.IsNullOrWhiteSpace(issuer))
        {
            var candidate = issuer.Trim();

            foreach (var tenantId in options.AllowedTenants)
            {
                if (string.Equals(
                    candidate,
                    IssuerFor(options.Instance, tenantId),
                    StringComparison.OrdinalIgnoreCase))
                {
                    return issuer;
                }
            }
        }

        throw new SecurityTokenInvalidIssuerException(
            $"El emisor del token no corresponde a ninguno de los {options.AllowedTenants.Count} " +
            "inquilinos permitidos.")
        {
            InvalidIssuer = issuer
        };
    }

    /// <summary>Adapta <see cref="Validate"/> al delegado que espera <see cref="TokenValidationParameters"/>.</summary>
    public static IssuerValidator Create(EntraOptions options) =>
        (issuer, token, parameters) => Validate(issuer, options, token, parameters);
}
