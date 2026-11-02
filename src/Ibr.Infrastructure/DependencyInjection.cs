using Ibr.Application.Auth;
using Ibr.Application.Buk;
using Ibr.Application.Integrations;
using Ibr.Infrastructure.Integrations;
using Ibr.Application.Maestros;
using Ibr.Application.Portals;
using Ibr.Application.Users;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Auth;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Portals;
using Ibr.Infrastructure.Users;
using Ibr.Infrastructure.Vacations;
using Ibr.Infrastructure.Maestros;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Ibr.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        string? contentRootPath = null)
    {
        // La fábrica da DbContexts independientes (PortalService); el DbContext scoped sigue disponible para el resto.
        services.AddDbContextFactory<IbrDbContext>(options =>
            options.UseSqlServer(configuration.GetConnectionString("Default")));
        services.AddScoped(provider => provider.GetRequiredService<IDbContextFactory<IbrDbContext>>().CreateDbContext());

        // Reloj único: "hoy" de negocio en Lima y marcas de auditoría en UTC (ver PeruTime).
        services.AddSingleton(TimeProvider.System);

        services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IMaestrosService, MaestrosService>();
        services.AddScoped<IPortalService, PortalService>();

        // ---- Integraciones (genérico: la conexión de la BD manda, no hay token global) ----
        services.AddSingleton<ISensitiveHeaders, SensitiveHeadersProvider>();
        services.AddSingleton<IOAuthTokenCache, OAuthTokenCache>();

        services.AddHttpClient(IntegrationClientFactory.ClientName, client =>
        {
            // Buk puede tardar más de un minuto en responder employees y devuelve datos voluminosos.
            client.Timeout = TimeSpan.FromMinutes(5);
        });

        // Sin esto, el pipeline de IHttpClientFactory escribe TODOS los headers en nivel Trace sin
        // redactar: el auth_token de Buk y el Authorization: Bearer acabarían en el log.
        services.AddOptions<HttpClientFactoryOptions>(IntegrationClientFactory.ClientName)
            .Configure<ISensitiveHeaders>((options, headers) => options.ShouldRedactHeaderValue = headers.IsSensitive);

        services.AddScoped<IConnectionSecretResolver, ConnectionSecretResolver>();
        services.AddScoped<IIntegrationConnectionHooks, IntegrationConnectionHooks>();
        services.AddScoped<IIntegrationClientFactory, IntegrationClientFactory>();
        services.AddScoped<IIntegrationConnectionTester, IntegrationConnectionTester>();
        services.AddScoped<IIntegrationRunner, IntegrationRunner>();
        services.AddScoped<IIntegrationAuthenticator, ApiKeyHeaderAuthenticator>();
        services.AddScoped<IIntegrationAuthenticator, OAuth2RefreshTokenAuthenticator>();
        services.AddScoped<IIntegrationAuthenticator, NoAuthenticator>();

        // ---- Proveedores: cada job se registra por Provider + Code ----
        services.Configure<BukOptions>(configuration.GetSection(BukOptions.SectionName));
        services.AddScoped<IBukApiClient, BukApiClient>();
        services.AddScoped<IBukSyncService, BukSyncService>();
        services.AddScoped<IIntegrationJob, BukEmployeesJob>();
        services.AddScoped<IIntegrationJob, BukVacationsJob>();
        services.AddScoped<IVacationSyncService, VacationSyncService>();
        services.AddScoped<IVacationAdminService, VacationAdminService>();
        services.AddSingleton<IVacationSettingsService>(new VacationSettingsService(contentRootPath));
        services.AddScoped<IVacationTeamService, VacationTeamService>();
        return services;
    }
}
