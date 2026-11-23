using Ibr.Application.Integrations;
using Ibr.Application.Maestros;
using Ibr.Application.Portals;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Users;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Maestros;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Portals;
using Ibr.Infrastructure.Remuneraciones;
using Ibr.Infrastructure.Users;
using Ibr.Infrastructure.Vacations;
using Ibr.Infrastructure.Vacations.Indicators;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Caching.Memory;

namespace Ibr.Tests;

/// <summary>
/// Prueba de concurrencia del grafo DI real (el mismo patrón que produce el circuito de Blazor
/// Server: servicios Scoped resueltos desde UN scope y varias operaciones async en vuelo a la vez).
/// Antes de la corrección, todos los servicios compartían el IbrDbContext del scope y el primer
/// solape lanzaba InvalidOperationException ("A second operation was started..."). Ahora cada
/// operación crea su propio contexto vía IDbContextFactory.
/// </summary>
public sealed class DbContextConcurrencyTests : IAsyncLifetime
{
    private readonly string _databasePath = Path.Combine(AppContext.BaseDirectory, $"ibr-concurrency-{Guid.NewGuid():N}.db");
    private ServiceProvider _provider = null!;

    private string ConnectionString => $"Data Source={_databasePath}";

    public async Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        // Registro idéntico a AddInfrastructure: fábrica + contexto Scoped (controladores).
        services.AddDbContextFactory<IbrDbContext>(options => options.UseSqlite(ConnectionString));
        services.AddScoped(provider => provider.GetRequiredService<IDbContextFactory<IbrDbContext>>().CreateDbContext());

        services.AddSingleton<IVacationSettingsService>(new VacationSettingsService(AppContext.BaseDirectory));
        services.AddScoped<Ibr.Application.Auth.IImpersonationWriteGuard, AllowAllWriteGuard>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IVacationAdminService, VacationAdminService>();
        services.AddScoped<IPortalService, PortalService>();
        services.AddScoped<IMaestrosService, MaestrosService>();
        services.AddScoped<IRemuneracionesService, RemuneracionesService>();
        services.AddScoped<IIndicatorSnapshotService, IndicatorSnapshotService>();
        services.AddScoped<IConnectionSecretResolver, ConnectionSecretResolver>();

        _provider = services.BuildServiceProvider();

        await using (var db = _provider.GetRequiredService<IDbContextFactory<IbrDbContext>>().CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Positions.Add(new Position { PositionId = 1, PositionName = "Developer", Department = "TI" });
            db.Users.Add(new User
            {
                UserId = 1, FirstName = "Ada", LastName = "Lovelace", Email = "ada@example.test",
                PositionId = 1, IsActive = true, CreatedAt = DateTime.UtcNow
            });
            db.IntegrationConnections.Add(new IntegrationConnection
            {
                ConnectionId = 1, ConnectionName = "Buk Principal", Provider = IntegrationProvider.Buk,
                BaseUrl = "https://ibrlatam.buk.pe/api/v1/peru/", AuthHeaderName = "auth_token",
                AuthType = IntegrationAuthType.ApiKeyHeader, SecretKey = "Integrations:Buk:Main:Token",
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }
    }

    public async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (File.Exists(_databasePath)) File.Delete(_databasePath);
    }

    /// <summary>
    /// Causa raíz documentada: dos consultas solapadas sobre la MISMA instancia de contexto
    /// lanzan InvalidOperationException ("A second operation was started..."). Así fallaban los
    /// servicios cuando compartían el IbrDbContext del circuito. Se fuerza la solapa con una
    /// consulta recursiva lenta en otro hilo mientras la instancia sigue ocupada.
    /// </summary>
    [Fact]
    public async Task SharedContext_OverlappingQueries_ThrowsSecondOperation()
    {
        await using var shared = _provider.GetRequiredService<IDbContextFactory<IbrDbContext>>().CreateDbContext();

        // Semilla y tiempo de la consulta lenta: ~200 ms de lectura sostenida dejan una ventana
        // amplia para lanzar la segunda operación con la instancia aún registrada como ocupada.
        const string heavy =
            "WITH RECURSIVE cnt(x) AS (VALUES(1) UNION ALL SELECT x+1 FROM cnt WHERE x < 500000) " +
            "SELECT CAST(COUNT(*) AS INTEGER) AS Value FROM cnt";

        InvalidOperationException? observed = null;
        for (var attempt = 0; attempt < 30 && observed is null; attempt++)
        {
            var first = Task.Run(() => shared.Database.SqlQueryRaw<long>(heavy).ToListAsync());
            try
            {
                await Task.Delay(20);

                try
                {
                    _ = await shared.Users.CountAsync();
                    await first;
                }
                catch (InvalidOperationException exception) when (
                    exception.Message.Contains("second operation", StringComparison.Ordinal))
                {
                    observed = exception;
                    break;
                }
                catch (InvalidOperationException)
                {
                    // El primer hilo lanzó la misma guarda al ser el segundo quien ocupaba el contexto:
                    // se limpia y se reintenta.
                    try { await first; } catch (InvalidOperationException late) when (
                        late.Message.Contains("second operation", StringComparison.Ordinal))
                    {
                        observed = late;
                    }
                }
            }
            finally
            {
                // Nunca dejar la consulta pesada en vuelo: al salir del test se libera la conexión
                // y SQLite no debe quedar con la base bloqueada.
                try { await first; } catch { /* la guarda de concurrencia ya se validó o se reintenta */ }
            }
        }

        Assert.NotNull(observed);
        Assert.Contains("second operation", observed!.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Veinte operaciones de servicios distintos resueltas desde UN único scope (simulación del
    /// circuito) lanzadas a la vez sin await previo: con el fix cada operación abre su propio
    /// contexto y ninguna puede solaparse sobre la misma instancia.
    /// </summary>
    [Fact]
    public async Task TwentyOverlappingOperations_FromOneScope_DoNotShareContext()
    {
        await using var scope = _provider.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserService>();
        var admin = scope.ServiceProvider.GetRequiredService<IVacationAdminService>();
        var portals = scope.ServiceProvider.GetRequiredService<IPortalService>();
        var maestros = scope.ServiceProvider.GetRequiredService<IMaestrosService>();
        var remuneration = scope.ServiceProvider.GetRequiredService<IRemuneracionesService>();
        var snapshots = scope.ServiceProvider.GetRequiredService<IIndicatorSnapshotService>();
        var secrets = scope.ServiceProvider.GetRequiredService<IConnectionSecretResolver>();

        var tasks = new List<Task>();
        for (var i = 0; i < 20; i++)
        {
            tasks.Add((i % 7) switch
            {
                0 => Task.Run(async () => Assert.NotEmpty(await users.GetActiveAsync())),
                1 => Task.Run(async () => await admin.GetKpisAsync()),
                2 => Task.Run(async () => await portals.GetPortalsAsync(1)),
                3 => Task.Run(async () => await maestros.GetRecordsAsync("portales")),
                4 => Task.Run(async () => await maestros.GetLookupsAsync("portales")),
                5 => Task.Run(async () => await remuneration.GetConveniosAsync()),
                _ => Task.Run(async () => await snapshots.GetAsync(new IndicatorQuery(2026, 11), 1, unrestricted: true)),
            });
        }

        // Ninguna debe lanzar InvalidOperationException por contexto compartido.
        await Task.WhenAll(tasks);

        Assert.Equal(20, tasks.Count(task => task.IsCompletedSuccessfully));
    }

    /// <summary>
    /// El solape más realista: dos llamadas del MISMO servicio instanciado una vez (como hace la
    /// página con TeamService/AdminService mientras otra carga sigue en vuelo).
    /// </summary>
    [Fact]
    public async Task SameServiceInstance_ConcurrentCalls_Succeed()
    {
        await using var scope = _provider.CreateAsyncScope();
        var admin = scope.ServiceProvider.GetRequiredService<IVacationAdminService>();

        var searches = Enumerable.Range(0, 10)
            .Select(_ => admin.SearchEmployeesAsync("a"))
            .ToList();
        var kpis = Enumerable.Range(0, 10)
            .Select(_ => admin.GetKpisAsync())
            .ToList();

        await Task.WhenAll([.. searches, .. kpis]);

        Assert.All(searches, task => Assert.NotNull(task.Result));
    }

    /// <summary>Lecturas y escrituras simultáneas de maestro no corrompen ni bloquean el pool.</summary>
    [Fact]
    public async Task ConcurrentReadsAndLookups_SurviveWithoutPoolDeadlock()
    {
        await using var scope = _provider.CreateAsyncScope();
        var maestros = scope.ServiceProvider.GetRequiredService<IMaestrosService>();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await Parallel.ForEachAsync(
            Enumerable.Range(0, 20),
            new ParallelOptions { MaxDegreeOfParallelism = 20 },
            async (index, cancellationToken) =>
            {
                if (index % 2 == 0)
                {
                    await maestros.GetRecordsAsync("usuarios", cancellationToken);
                }
                else
                {
                    await maestros.GetLookupsAsync("usuarios", cancellationToken);
                }
            });
        stopwatch.Stop();

        // Con pool agotado o bloqueo cruzado esto tardaría minutos (timeout de comando), no segundos.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), $"Tardó {stopwatch.ElapsedMilliseconds} ms.");
    }
}
