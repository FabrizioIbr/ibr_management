using Ibr.Application.Mail;
using Ibr.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Ibr.Tests.Web;

/// <summary>
/// Host real de la aplicación con SQLite en memoria y autenticación de prueba. El esquema de
/// autenticación vive solo aquí; el código de producción no lo conoce.
/// </summary>
public sealed class IbrWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection;
    private readonly bool _replaceAuthentication;

    public RecordingMailService Mail { get; } = new();

    public IbrWebApplicationFactory(bool replaceAuthentication = true)
    {
        _replaceAuthentication = replaceAuthentication;
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        // Usuarios_Roles.AssignedAt / UserPortals.AssignedAt usan DEFAULT (getdate()).
        _connection.CreateFunction("getdate", () => DateTime.Now);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        _connection.CreateFunction("getutcdate", () => DateTime.UtcNow);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Program exige que Entra esté configurado para arrancar; aquí no se usa.
                ["Auth:EntraId:TenantId"] = "11111111-1111-1111-1111-111111111111",
                ["Auth:EntraId:ClientId"] = "22222222-2222-2222-2222-222222222222",
                ["Auth:EntraId:ClientSecret"] = "solo-pruebas"
            });
        });

        builder.ConfigureServices(services =>
        {
            // Los servicios de fondo no aportan a las pruebas y tocarían la BD.
            foreach (var hosted in services.Where(d => d.ServiceType == typeof(IHostedService)).ToList())
            {
                services.Remove(hosted);
            }

            services.RemoveAll<IDbContextFactory<IbrDbContext>>();
            services.RemoveAll<DbContextOptions<IbrDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<IbrDbContext>>();
            services.RemoveAll<IMailService>();
            services.AddSingleton<IMailService>(Mail);

            var sqliteOptions = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlite(_connection)
                .Options;
            services.AddSingleton<IDbContextFactory<IbrDbContext>>(new SqliteContextFactory(sqliteOptions));

            // El esquema por defecto pasa a ser el de pruebas (reemplaza la cookie/OIDC solo aquí).
            if (_replaceAuthentication)
            {
                services.AddAuthentication(TestAuthHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
            }
        });
    }

    /// <summary>Crea el esquema y ejecuta el sembrado indicado.</summary>
    public async Task SeedAsync(Func<IbrDbContext, Task> seed)
    {
        using var scope = Services.CreateScope();
        await using var db = await scope.ServiceProvider
            .GetRequiredService<IDbContextFactory<IbrDbContext>>()
            .CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
        await seed(db);
        await db.SaveChangesAsync();
    }

    public HttpClient CreateApiClient() =>
        CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private sealed class SqliteContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _connection.Dispose();
    }
}
