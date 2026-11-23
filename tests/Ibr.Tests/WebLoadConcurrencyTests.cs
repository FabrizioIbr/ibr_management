using System.Net;
using Ibr.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ibr.Tests;

/// <summary>
/// Carga HTTP: 20 requests simultÃ¡neas contra /health atravesando la pipeline real
/// (WebApplicationFactory). El contexto Scoped de cada request se resuelve ahora desde la
/// fÃ¡brica (un contexto por request); el proveedor SQL Server se sustituye por SQLite para
/// poder probar sin instancia, y se retira el AuthorizeFilter global solo en este entorno de prueba.
/// </summary>
public sealed class WebLoadConcurrencyTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(AppContext.BaseDirectory, $"ibr-load-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _factory;

    public WebLoadConcurrencyTests()
    {
        var connectionString = $"Data Source={_databasePath}";
        using (var db = new IbrDbContext(new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connectionString).Options))
        {
            db.Database.EnsureCreated();
        }

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    // AddInfrastructure solo necesita una cadena SQL vÃ¡lida: el provider real
                    // se reemplaza por SQLite en ConfigureTestServices.
                    ["ConnectionStrings:Default"] = "Server=localhost;Database=ibr-load-test;Trusted_Connection=True;TrustServerCertificate=True;",
                    ["Auth:EntraId:TenantId"] = "tenant-de-prueba",
                    ["Auth:EntraId:ClientId"] = "client-de-prueba",
                    ["Auth:EntraId:ClientSecret"] = "secret-de-prueba",
                }));

            builder.ConfigureTestServices(services =>
            {
                // Quitar TODAS las registrations del proveedor SQL Server: en EF Core 9+ la acción
                // de options vive en IDbContextOptionsConfiguration<T>, no solo en DbContextOptions<T>.
                var stale = services.Where(descriptor =>
                    descriptor.ServiceType == typeof(DbContextOptions<IbrDbContext>)
                    || descriptor.ServiceType == typeof(DbContextOptions)
                    || descriptor.ServiceType == typeof(IDbContextFactory<IbrDbContext>)
                    || descriptor.ServiceType == typeof(IbrDbContext)
                    || descriptor.ServiceType.Name.StartsWith("IDbContextOptionsConfiguration", StringComparison.Ordinal)).ToList();
                foreach (var descriptor in stale) services.Remove(descriptor);

                services.AddDbContextFactory<IbrDbContext>(options => options.UseSqlite(connectionString));
                services.AddScoped(provider => provider.GetRequiredService<IDbContextFactory<IbrDbContext>>().CreateDbContext());
                services.AddScoped<Ibr.Application.Auth.IImpersonationWriteGuard, AllowAllWriteGuard>();

                // El filtro global exige sesiÃ³n; la sonda de carga no navega el login Entra.
                services.Configure<MvcOptions>(options => options.Filters.Clear());
            });
        });
    }

    [Fact]
    public async Task TwentyConcurrentRequests_AlwaysOk_AndNoSharedContext()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => client.GetAsync("/health")));

        var bodies = await Task.WhenAll(responses.Select(response => response.Content.ReadAsStringAsync()));
        Assert.True(
            responses.All(response => response.StatusCode == HttpStatusCode.OK),
            $"status={responses[0].StatusCode} body={bodies[0]}");
        Assert.All(bodies, body => Assert.Contains("ok", body, StringComparison.Ordinal));
    }

    public void Dispose()
    {
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        if (File.Exists(_databasePath)) File.Delete(_databasePath);
    }
}
