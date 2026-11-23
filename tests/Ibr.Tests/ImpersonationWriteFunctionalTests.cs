using Ibr.Application.Auth;
using Ibr.Application.Maestros;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Maestros;
using Ibr.Infrastructure.MasterData;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ibr.Tests;

/// <summary>
/// Bajo suplantación, una operación de escritura de cada servicio de app se corta con
/// <see cref="ImpersonationWriteDeniedException"/> antes de tocar la BD.
/// </summary>
public sealed class ImpersonationWriteFunctionalTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private IbrDbContext _db = null!;
    private FixedClock _clock = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(_options);
        await _db.Database.EnsureCreatedAsync();
        _clock = new FixedClock(new DateTimeOffset(2026, 11, 11, 12, 0, 0, TimeSpan.Zero));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Every_app_write_service_denies_and_changes_nothing()
    {
        var guard = new DenyWriteGuard();
        var factory = new TestDbContextFactory(_options);
        var cache = new MemoryCache(new MemoryCacheOptions());

        var maestros = new MaestrosService(
            factory, new ServiceCollection().BuildServiceProvider(), cache, guard);
        var team = new VacationTeamService(
            factory, null!, null!, _clock, cache, null!,
            NullLogger<VacationTeamService>.Instance, true, guard);
        var workbench = new RemuneracionesWorkbenchService(
            factory, null!, null!, guard, _clock,
            NullLogger<RemuneracionesWorkbenchService>.Instance);
        var import = new ReporteExcelImportService(
            factory, _clock, new ConfigurationBuilder().Build(), guard, AppContext.BaseDirectory);
        var consolidator = new VacationLedgerConsolidatorService(factory, guard, _clock);
        var remuneraciones = new RemuneracionesService(factory, guard, _clock);

        await AssertDeniedAsync(() => maestros.SaveAsync("portales", new Dictionary<string, object?>()));
        await AssertDeniedAsync(() => team.PlanificarAsync(
            bossEmployeeId: 10,
            targetEmployeeId: 11,
            start: new DateOnly(2026, 12, 1),
            end: new DateOnly(2026, 12, 5),
            unrestricted: false));
        await AssertDeniedAsync(() => workbench.UpdateLedgerCellAsync(1, null!));
        await AssertDeniedAsync(() => import.ImportarCrudoAsync(new DateOnly(2026, 11, 18)));
        await AssertDeniedAsync(() => consolidator.ConsolidarCaminoFelizAsync());
        await AssertDeniedAsync(() => remuneraciones.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 1m, new DateOnly(2025, 1, 15), false, false, "Activo")));

        Assert.Equal(0, await _db.Portals.CountAsync());
        Assert.Equal(0, await _db.VacationPlans.CountAsync());
        Assert.Equal(0, await _db.LedgerFinales.CountAsync());
        Assert.Equal(0, await _db.ConveniosAcumulacion.CountAsync());
    }

    private static async Task AssertDeniedAsync(Func<Task> action) =>
        await Assert.ThrowsAsync<ImpersonationWriteDeniedException>(action);

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options)
        : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
    }
}
