using Ibr.Application.Integrations;
using Ibr.Application.Zoho;
using Ibr.Infrastructure.Integrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Zoho;

/// <summary>
/// Registro aislado de Zoho: no depende de la base de datos, así la herramienta de consola puede
/// resolver <see cref="IZohoAuthService"/> sin arrancar toda la infraestructura.
/// </summary>
public static class ZohoServiceCollectionExtensions
{
    public static IServiceCollection AddZohoInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.TryAddSingleton<ISensitiveHeaders, SensitiveHeadersProvider>();
        services.TryAddSingleton(TimeProvider.System);

        services.Configure<ZohoOptions>(configuration.GetSection(ZohoOptions.SectionName));

        services.AddHttpClient(ZohoOptions.HttpClientName, (provider, client) =>
        {
            var settings = provider.GetRequiredService<IOptions<ZohoOptions>>().Value;
            client.Timeout = TimeSpan.FromSeconds(Math.Max(5, settings.HttpTimeoutSeconds));
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        });

        // Nunca escribir el Bearer/Zoho-oauthtoken en el log de la fábrica de HttpClient.
        services.AddOptions<HttpClientFactoryOptions>(ZohoOptions.HttpClientName)
            .Configure<ISensitiveHeaders>((options, headers) => options.ShouldRedactHeaderValue = headers.IsSensitive);

        services.TryAddSingleton<IZohoAuthService, ZohoAuthService>();
        return services;
    }
}

