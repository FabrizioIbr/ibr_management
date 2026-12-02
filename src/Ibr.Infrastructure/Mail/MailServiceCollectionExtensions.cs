using Ibr.Application.Integrations;
using Ibr.Application.Mail;
using Ibr.Infrastructure.Integrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;

namespace Ibr.Infrastructure.Mail;

/// <summary>
/// Registro aislado del correo. No depende de la base de datos, así una herramienta de consola
/// puede resolver <see cref="IMailService"/> sin arrancar toda la infraestructura.
/// </summary>
public static class MailServiceCollectionExtensions
{
    public static IServiceCollection AddMailInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.TryAddSingleton<ISensitiveHeaders, SensitiveHeadersProvider>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(MailOptionsFactory.Create(configuration));

        services.AddHttpClient(GraphMailService.ClientName, (provider, client) =>
        {
            var mail = provider.GetRequiredService<MailOptions>();
            client.Timeout = TimeSpan.FromSeconds(Math.Max(5, mail.HttpTimeoutSeconds));
        });

        // Igual que el cliente de integraciones: nunca escribir el Bearer en el log de la fábrica.
        services.AddOptions<HttpClientFactoryOptions>(GraphMailService.ClientName)
            .Configure<ISensitiveHeaders>((options, headers) => options.ShouldRedactHeaderValue = headers.IsSensitive);

        services.TryAddSingleton<IMailService, GraphMailService>();
        return services;
    }
}
