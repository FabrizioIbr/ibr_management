using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ibr.Tests;

/// <summary>
/// El jefe interno (BossIdMap) reemplaza al jefe que reporta Buk (BossId) en la jerarquía
/// operativa de vacaciones e indicadores.
/// </summary>
public sealed class EmployeeBossMapHierarchyTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private VacationTeamService _service = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true });
        _db.Employees.AddRange(
            Employee(1, "Erick"),                                  // jefe de todos en Buk
            Employee(2, "A", bossId: 1),                           // sigue reportando a Erick
            Employee(3, "D", bossId: 1),                           // sigue reportando a Erick
            Employee(4, "B", bossId: 1, bossIdMap: 2),             // interno: A
            Employee(5, "C", bossId: 1, bossIdMap: 2),             // interno: A
            Employee(6, "E", bossId: 1, bossIdMap: 3),             // interno: D
            Employee(7, "F", bossId: 2),                           // sin map: cae a Buk
            Employee(8, "G", bossId: 3, bossIdMap: 2));            // map pisa a Buk

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var factory = new TestDbContextFactory(options);
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        _service = new VacationTeamService(
            factory,
            new FakeSettings(),
            new FakeAdminService(),
            new FixedClock(Now),
            new MemoryCache(new MemoryCacheOptions()),
            scopeFactory,
            NullLogger<VacationTeamService>.Instance);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Internal_boss_moves_subordinates_without_changing_Buk_tree()
    {
        // Erick sigue viendo todo su árbol original.
        Assert.True(await _service.IsInScopeAsync(1, 4));
        Assert.True(await _service.IsInScopeAsync(1, 6));

        // A gestiona a B y C, y no a E (que pasó a D).
        Assert.True(await _service.IsInScopeAsync(2, 4));
        Assert.True(await _service.IsInScopeAsync(2, 5));
        Assert.False(await _service.IsInScopeAsync(2, 6));

        // D gestiona a E, y no a B/C.
        Assert.True(await _service.IsInScopeAsync(3, 6));
        Assert.False(await _service.IsInScopeAsync(3, 4));
    }

    [Fact]
    public async Task Null_map_falls_back_to_Buk_boss_and_map_overrides_when_present()
    {
        // F no tiene map: su jefe es el de Buk (A).
        Assert.True(await _service.IsInScopeAsync(2, 7));

        // G reporta a D en Buk, pero el map lo mueve a A.
        Assert.True(await _service.IsInScopeAsync(2, 8));
        Assert.False(await _service.IsInScopeAsync(3, 8));
    }

    private static Employee Employee(int id, string name, int? bossId = null, int? bossIdMap = null) => new()
    {
        EmployeeId = id,
        CompanyId = 2,
        FullName = name,
        Email = $"user{id}@example.test",
        Status = "activo",
        BossId = bossId,
        BossIdMap = bossIdMap,
        HireDate = new DateOnly(2020, 1, 1)
    };

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 30);

        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class FakeAdminService : IVacationAdminService
    {
        public Task<VacationKpisDto> GetKpisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new VacationKpisDto(0, 0, 0, 0));

        public Task<IReadOnlyList<VacationRequestDto>> SearchRequestsAsync(VacationRequestFilterDto filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VacationRequestDto>>([]);

        public Task<IReadOnlyList<EmployeeSearchDto>> SearchEmployeesAsync(string term, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<EmployeeSearchDto>>([]);

        public Task<EmployeeVacationDto?> GetEmployeeVacationsAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<EmployeeVacationDto?>(null);

        public Task<IReadOnlyList<VacationAuditDto>> GetAuditoriaAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VacationAuditDto>>([]);
    }
}
