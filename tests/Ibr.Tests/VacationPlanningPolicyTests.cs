using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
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
/// Casos de aceptación de Planificación con política efectiva Freeze/Carry.
/// Freeze: el riesgo de las bolsas vigentes manda; los vencidos solo indemnizan cuando no hay
/// próximos a vencer. Carry: se conserva la regla vigente (los vencidos clasifican primero).
/// </summary>
public sealed class VacationPlanningPolicyTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private DbContextOptions<IbrDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(_options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        _db.Employees.AddRange(
            new Employee { EmployeeId = 1, CompanyId = 2, FullName = "Jefa Uno", Email = "jefa@example.test", Status = "activo" },
            new Employee { EmployeeId = 2, CompanyId = 2, FullName = "Andersson", Email = "andersson@example.test", Status = "activo", BossId = 1 },
            new Employee { EmployeeId = 3, CompanyId = 2, FullName = "Piero", Email = "piero@example.test", Status = "activo", BossId = 1 });

        // Andersson: 36.92 pendientes, 21 vencidos y sin bolsas vigentes por vencer.
        _db.LedgerFinales.AddRange(
            Ledger(2, "2025-2026", VacationLedgerCategory.Legales, pending: 36.92m, expires: null),
            Ledger(2, "2024-2025", VacationLedgerCategory.LegalesVencidas, pending: 21m, expires: null),

            // Piero: 50.58 pendientes, 3 vencidos y 30 por vencer el 17/03/2027.
            Ledger(3, "2025-2026", VacationLedgerCategory.Legales, pending: 30m, expires: new DateOnly(2027, 3, 17)),
            Ledger(3, "2025-2026B", VacationLedgerCategory.Legales, pending: 20.58m, expires: new DateOnly(2027, 9, 1)),
            Ledger(3, "2024-2025", VacationLedgerCategory.LegalesVencidas, pending: 3m, expires: null));

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Freeze_classifies_upcoming_risk_before_expired_days()
    {
        var service = Service(enableRegularizacion: false);

        Assert.Equal(ExpiredDaysPolicy.Freeze, service.EffectiveExpiredDaysPolicy);

        var balances = await service.GetBalancesAsync(1, unrestricted: false);

        var andersson = Assert.Single(balances, balance => balance.EmployeeId == 2);
        Assert.Equal(36.92m, andersson.DaysPending);
        Assert.Equal(21m, andersson.DaysVencido);
        Assert.Equal(0m, andersson.UpcomingExpirationDays);
        Assert.Equal("regularizacion", andersson.Priority);

        var piero = Assert.Single(balances, balance => balance.EmployeeId == 3);
        Assert.Equal(50.58m, piero.DaysPending);
        Assert.Equal(3m, piero.DaysVencido);
        Assert.Equal(30m, piero.UpcomingExpirationDays);
        Assert.Equal(new DateOnly(2027, 3, 17), piero.NextExpiration);
        Assert.Equal("alto", piero.Priority);
    }

    [Fact]
    public async Task Carry_keeps_expired_days_first_and_never_adds_them_to_upcoming()
    {
        var service = Service(enableRegularizacion: true);

        Assert.Equal(ExpiredDaysPolicy.Carry, service.EffectiveExpiredDaysPolicy);

        var balances = await service.GetBalancesAsync(1, unrestricted: false);

        var andersson = Assert.Single(balances, balance => balance.EmployeeId == 2);
        Assert.Equal(21m, andersson.DaysVencido);
        Assert.Equal(0m, andersson.UpcomingExpirationDays);
        Assert.Equal("regularizacion", andersson.Priority);

        var piero = Assert.Single(balances, balance => balance.EmployeeId == 3);
        Assert.Equal(3m, piero.DaysVencido);
        Assert.Equal(30m, piero.UpcomingExpirationDays);
        Assert.Equal("regularizacion", piero.Priority);
    }

    private VacationTeamService Service(bool enableRegularizacion)
    {
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        return new VacationTeamService(
            new TestDbContextFactory(_options),
            new FakeSettings(),
            null!,
            new FixedClock(Now),
            new MemoryCache(new MemoryCacheOptions()),
            scopeFactory,
            NullLogger<VacationTeamService>.Instance,
            enableRegularizacion);
    }

    private static VacationLedgerFinal Ledger(
        int employeeId,
        string period,
        string bagType,
        decimal pending,
        DateOnly? expires,
        decimal accumulated = 0m) => new()
    {
        EmployeeId = employeeId,
        Period = period,
        BagType = bagType,
        EarnedDays = 30m,
        PendingBalance = pending,
        AccumulatedDays = accumulated,
        MaxUseDate = expires,
        CalculatedAt = Now.UtcDateTime
    };

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(180, 90);

        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }
}
