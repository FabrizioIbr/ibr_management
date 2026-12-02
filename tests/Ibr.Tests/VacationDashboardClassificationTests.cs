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

public sealed class VacationDashboardClassificationTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 15, 0, 0, TimeSpan.Zero);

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

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        _db.Employees.AddRange(
            Employee(1, "Jefa Uno", bossId: null),
            Employee(2, "Crítico Dos", bossId: 1),
            Employee(3, "Regularización Tres", bossId: 1),
            Employee(4, "Alto Cuatro", bossId: 1),
            Employee(5, "Normal Cinco", bossId: 1),
            Employee(6, "Vencido con Por Vencer Seis", bossId: 1),
            Employee(7, "Acumulado Siete", bossId: 1));

        _db.LedgerFinales.AddRange(
            Ledger(2, "2025-2026", VacationLedgerCategory.Legales, pending: 22m, expires: new DateOnly(2026, 12, 31)),
            Ledger(2, "2026-2027", VacationLedgerCategory.Legales, pending: 27.5m, expires: null),
            Ledger(3, "2025-2026", VacationLedgerCategory.Legales, pending: 5m, expires: new DateOnly(2027, 6, 1), expired: 5m),
            Ledger(4, "2025-2026", VacationLedgerCategory.Legales, pending: 10m, expires: new DateOnly(2027, 3, 15)),
            Ledger(5, "2025-2026", VacationLedgerCategory.Legales, pending: 10m, expires: null),
            Ledger(6, "2025-2026", VacationLedgerCategory.Legales, pending: 4m, expires: new DateOnly(2027, 1, 15)),
            Ledger(6, "2024-2025", VacationLedgerCategory.LegalesVencidas, pending: 7m, expires: null),
            // Convenio de acumulación: 3 días en su última oportunidad, sin vencidos pendientes.
            Ledger(7, "2023-2024", VacationLedgerCategory.LegalesVencidas, pending: 0m,
                expires: new DateOnly(2027, 5, 1), accumulated: 3m));

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var factory = new TestDbContextFactory(options);
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        _service = new VacationTeamService(
            factory,
            new FakeSettings(),
            null!,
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
    public async Task Dashboard_uses_the_worst_case_priority_from_the_corrected_history()
    {
        var balances = await _service.GetBalancesAsync(1, unrestricted: false);

        var critical = Assert.Single(balances, balance => balance.EmployeeId == 2);
        Assert.Equal("critico", critical.Priority);
        Assert.Equal("critico", critical.RiskLevel);
        Assert.Equal(22m, critical.DaysCritico);
        Assert.Equal(0m, critical.DaysAlerta);
        Assert.Equal(49.5m, critical.DaysPending);

        var regularization = Assert.Single(balances, balance => balance.EmployeeId == 3);
        Assert.Equal("regularizacion", regularization.Priority);
        Assert.Equal("vencido", regularization.RiskLevel);
        Assert.Equal(5m, regularization.DaysVencido);

        var high = Assert.Single(balances, balance => balance.EmployeeId == 4);
        Assert.Equal("alto", high.Priority);
        Assert.Equal(10m, high.DaysAlerta);

        var normal = Assert.Single(balances, balance => balance.EmployeeId == 5);
        Assert.Equal("normal", normal.Priority);
        Assert.Equal(0m, normal.DaysCritico);
        Assert.Equal(0m, normal.DaysAlerta);
    }

    [Fact]
    public async Task Upcoming_expiration_column_counts_only_current_bags()
    {
        var balances = await _service.GetBalancesAsync(1, unrestricted: false);

        // Crítico: 22 días por vencer en menos de 3 meses, sin vencidos.
        var critical = Assert.Single(balances, balance => balance.EmployeeId == 2);
        Assert.Equal(22m, critical.DiasPorVencer);
        Assert.Equal(22m, critical.UpcomingExpirationDays);

        // Vencidos: no se suman a «Próx. a vencer».
        var regularization = Assert.Single(balances, balance => balance.EmployeeId == 3);
        Assert.Equal(5m, regularization.DiasEnRiesgo);
        Assert.Equal(0m, regularization.UpcomingExpirationDays);

        // Con vencidos y vigentes, «Próx. a vencer» solo muestra las bolsas vigentes (4).
        var mixed = Assert.Single(balances, balance => balance.EmployeeId == 6);
        Assert.Equal("regularizacion", mixed.Priority);
        Assert.Equal(7m, mixed.DaysVencido);
        Assert.Equal(0m, mixed.DiasAcumulados);
        Assert.Equal(4m, mixed.DiasPorVencer);
        Assert.Equal(4m, mixed.UpcomingExpirationDays);
        Assert.Equal(11m, mixed.DiasEnRiesgo);

        // Acumulados por convenio: siguen contando como riesgo, pero no como próximo vencimiento.
        var accumulated = Assert.Single(balances, balance => balance.EmployeeId == 7);
        Assert.Equal("critico", accumulated.Priority);
        Assert.Equal("critico", accumulated.RiskLevel);
        Assert.Equal(3m, accumulated.DiasAcumulados);
        Assert.Equal(0m, accumulated.UpcomingExpirationDays);
        Assert.Equal(3m, accumulated.DiasEnRiesgo);
    }

    private static Employee Employee(int id, string name, int? bossId) => new()
    {
        EmployeeId = id,
        CompanyId = 2,
        FullName = name,
        Email = $"user{id}@example.test",
        Status = "activo",
        BossId = bossId
    };

    private static VacationLedgerFinal Ledger(
        int employeeId,
        string period,
        string bagType,
        decimal pending,
        DateOnly? expires,
        decimal expired = 0m,
        decimal accumulated = 0m) => new()
    {
        EmployeeId = employeeId,
        Period = period,
        BagType = bagType,
        EarnedDays = 30m,
        ExpiredDays = expired,
        AccumulatedDays = accumulated,
        PendingBalance = pending,
        MaxUseDate = expires,
        CalculatedAt = Now.UtcDateTime
    };

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 30);

        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }
}
