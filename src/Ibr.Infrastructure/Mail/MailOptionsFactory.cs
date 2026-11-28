using Ibr.Application.Mail;
using Microsoft.Extensions.Configuration;

namespace Ibr.Infrastructure.Mail;

/// <summary>
/// Resuelve la configuración de correo. Primero busca las variables de entorno sueltas
/// (<c>TENANT_ID</c>, <c>CLIENT_ID</c>, <c>CLIENT_SECRET</c>, <c>MAIL_SENDER</c>), luego la
/// sección <c>Mail</c> y, como respaldo, el App registration ya configurado en
/// <c>Auth:EntraId</c> (mismo tenant/cliente). Nunca expone los valores.
/// </summary>
internal static class MailOptionsFactory
{
    public static MailOptions Create(IConfiguration configuration) => new()
    {
        TenantId = First(configuration, "TENANT_ID", "Mail:TenantId", "Auth:EntraId:TenantId"),
        ClientId = First(configuration, "CLIENT_ID", "Mail:ClientId", "Auth:EntraId:ClientId"),
        ClientSecret = First(configuration, "CLIENT_SECRET", "Mail:ClientSecret", "Auth:EntraId:ClientSecret"),
        Sender = First(configuration, "MAIL_SENDER", "Mail:Sender"),
        SenderDisplayName = First(configuration, "MAIL_SENDER_NAME", "Mail:SenderDisplayName") ?? "Portal IBR"
    };

    private static string First(IConfiguration configuration, params string[] keys)
    {
        foreach (var key in keys)
        {
            var value = configuration[key];
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }

        return string.Empty;
    }
}
