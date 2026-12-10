using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Ibr.Tests;

/// <summary>
/// Caché del catálogo de definiciones: reutilización, invalidación tras escritura, carga
/// simultánea única, fallback deshabilitado y protección contra publicar datos anteriores a
/// una invalidación ocurrida durante la lectura.
/// </summary>
public sealed class VacationDefinitionCacheTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        db.VacationDefinitions.AddRange(
            new VacationDefinition { DefinitionId = 8, Code = "general", Name = "General" },
            new VacationDefinition { DefinitionId = 16, Code = "legales_vencidas", Name = "Vencidas" });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Cachea_y_se_invalida_tras_confirmar_la_escritura()
    {
        var cache = CreateCache();
        var first = await cache.GetAsync();
        Assert.Equal("General", first[8].Name);

        await UpdateDefinitionAsync(8, "General v2");

        var cached = await cache.GetAsync();
        Assert.Equal("General", cached[8].Name);

        cache.Invalidate();
        var refreshed = await cache.GetAsync();
        Assert.Equal("General v2", refreshed[8].Name);
    }

    [Fact]
    public async Task Cargas_simultaneas_comparten_una_sola_lectura()
    {
        var counter = new CountingDbContextFactory(new TestDbContextFactory(_options));
        var cache = CreateCache(factory: counter);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => cache.GetAsync()));

        Assert.Equal(1, counter.Created);
    }

    [Fact]
    public async Task Deshabilitada_lee_siempre_de_la_base()
    {
        var counter = new CountingDbContextFactory(new TestDbContextFactory(_options));
        var cache = CreateCache(config: Config(enabled: false), factory: counter);

        await cache.GetAsync();
        await cache.GetAsync();

        Assert.Equal(2, counter.Created);
    }

    [Fact]
    public async Task Invalidacion_durante_la_carga_no_publica_el_dato_anterior()
    {
        var blocking = new BlockingDbContextFactory(new TestDbContextFactory(_options));
        var cache = CreateCache(factory: blocking);

        var inFlight = cache.GetAsync();
        await blocking.Entered.Task;

        await UpdateDefinitionAsync(8, "General B");
        cache.Invalidate();
        blocking.Release();

        var first = await inFlight;
        Assert.Equal("General B", first[8].Name);

        // Si la lectura en vuelo se hubiera publicado tras la invalidación, esta segunda
        // llamada devolvería "General B" en vez de leer "General C".
        await UpdateDefinitionAsync(8, "General C");
        var second = await cache.GetAsync();
        Assert.Equal("General C", second[8].Name);
    }

    [Fact]
    public async Task Devuelve_copias_para_no_contaminar_la_cache()
    {
        var cache = CreateCache();
        var first = await cache.GetAsync();
        first[8].Name = "HACK";

        var second = await cache.GetAsync();
        Assert.Equal("General", second[8].Name);
    }

    private VacationDefinitionCache CreateCache(
        IConfiguration? config = null,
        IDbContextFactory<IbrDbContext>? factory = null) =>
        new(
            new MemoryCache(new MemoryCacheOptions()),
            factory ?? new TestDbContextFactory(_options),
            config ?? Config());

    private async Task UpdateDefinitionAsync(int definitionId, string name)
    {
        await using var db = new IbrDbContext(_options);
        var definition = await db.VacationDefinitions.FindAsync(definitionId);
        Assert.NotNull(definition);
        definition!.Name = name;
        await db.SaveChangesAsync();
    }

    private static IConfiguration Config(bool enabled = true, int minutes = 30) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Vacations:DefinitionsCache:Enabled"] = enabled ? "true" : "false",
                ["Vacations:DefinitionsCache:Minutes"] = minutes.ToString(),
            })
            .Build();

    private sealed class CountingDbContextFactory(IDbContextFactory<IbrDbContext> inner)
        : IDbContextFactory<IbrDbContext>
    {
        private int _created;

        public int Created => Volatile.Read(ref _created);

        public IbrDbContext CreateDbContext()
        {
            Interlocked.Increment(ref _created);
            return inner.CreateDbContext();
        }

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _created);
            return inner.CreateDbContextAsync(cancellationToken);
        }
    }

    private sealed class BlockingDbContextFactory(IDbContextFactory<IbrDbContext> inner)
        : IDbContextFactory<IbrDbContext>
    {
        private readonly SemaphoreSlim _gate = new(0, 1);
        private int _blocked;

        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IbrDbContext CreateDbContext() => inner.CreateDbContext();

        public async Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _blocked, 1) == 0)
            {
                Entered.TrySetResult();
                await _gate.WaitAsync(cancellationToken);
            }

            return await inner.CreateDbContextAsync(cancellationToken);
        }

        public void Release() => _gate.Release();
    }
}
