using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Alerts;
using Ibr.Application.Vacations.Indicators;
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
/// La alerta no crea un motor paralelo: su cálculo de riesgo debe coincidir con el motor
/// de Planificación (VacationTeamService) sobre el mismo ledger V2.
/// </summary>
public sealed class VacationAlertRiskCalculatorEquivalenceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 11, 19);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private TestDbContextFactory _factory = null!;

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
            Employee(6, "Mixto Seis", bossId: 1),
            Employee(7, "Acumulado Sin Saldo Siete", bossId: 1),
            Employee(8, "Acumulado Ocho", bossId: 1),
            Employee(9, "Con Truncas Nueve", bossId: 1));

        _db.LedgerFinales.AddRange(
            Ledger(2, "2025-2026", VacationLedgerCategory.Legales, 22m, new DateOnly(2026, 12, 31)),
            Ledger(2, "2026-2027", VacationLedgerCategory.Legales, 27.5m, null),
            Ledger(3, "2025-2026", VacationLedgerCategory.Legales, 5m, new DateOnly(2027, 6, 1), expired: 5m),
            Ledger(4, "2025-2026", VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 3, 15)),
            Ledger(5, "2025-2026", VacationLedgerCategory.Legales, 10m, null),
            Ledger(6, "2025-2026", VacationLedgerCategory.Legales, 4m, new DateOnly(2027, 1, 15)),
            Ledger(6, "2024-2025", VacationLedgerCategory.LegalesVencidas, 7m, null),
            Ledger(7, "2023-2024", VacationLedgerCategory.LegalesVencidas, 0m, new DateOnly(2027, 5, 1), accumulated: 3m),
            Ledger(8, "2024-2025", VacationLedgerCategory.LegalesVencidas, 10m, null, accumulated: 4m),
            Ledger(9, "2025-2026", VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 1, 15), truncated: 3m));

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _factory = new TestDbContextFactory(options);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Theory]
    [InlineData(ExpiredDaysPolicy.Carry)]
    [InlineData(ExpiredDaysPolicy.Freeze)]
    public async Task Los_dias_de_riesgo_coinciden_con_el_motor_de_planificacion(ExpiredDaysPolicy policy)
    {
        var service = TeamService(policy);
        var balances = await service.GetBalancesAsync(0, unrestricted: true);
        var ids = balances.Select(balance => balance.EmployeeId).ToArray();
        var clock = new FixedClock(Now);
        var snapshot = await new OfficialV2PlanningLedgerReader(clock).LoadAsync(_db, ids, Today);
        var rowsByEmployee = snapshot.Rows
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationLedgerFinal>)group.ToList());

        foreach (var balance in balances)
        {
            var risk = VacationAlertRiskCalculator.Calculate(
                balance.EmployeeId,
                rowsByEmployee.GetValueOrDefault(balance.EmployeeId) ?? [],
                [],
                [],
                Today,
                policy,
                snapshot.BlockedEmployees.Contains(balance.EmployeeId));

            Assert.Equal(balance.DaysVencido, risk.DiasVencidos);
            Assert.Equal(balance.DiasAcumulados, risk.DiasAcumulados);
            Assert.Equal(balance.DaysCritico, risk.DiasCriticos);
            Assert.Equal(balance.DaysAlerta, risk.DiasAltos);
            Assert.Equal(balance.DiasEnRiesgo, risk.DiasRiesgo);
        }
    }

    private VacationTeamService TeamService(ExpiredDaysPolicy policy)
    {
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        return new VacationTeamService(
            _factory,
            new FakeSettings(),
            null!,
            new FixedClock(Now),
            new MemoryCache(new MemoryCacheOptions()),
            scopeFactory,
            NullLogger<VacationTeamService>.Instance,
            enableRegularizacion: policy == ExpiredDaysPolicy.Carry,
            writeGuard: null,
            controlOptions: null,
            policyService: new FixedPolicyService(policy),
            planningLedgerReader: new OfficialV2PlanningLedgerReader(new FixedClock(Now)));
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
        decimal accumulated = 0m,
        decimal truncated = 0m) => new()
    {
        EmployeeId = employeeId,
        Period = period,
        BagType = bagType,
        EarnedDays = 30m,
        ExpiredDays = expired,
        AccumulatedDays = accumulated,
        TruncatedDays = truncated,
        PendingBalance = pending,
        MaxUseDate = expires,
        IsCurrent = true,
        CalculatedAt = Now.UtcDateTime
    };

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 30);

        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class FixedPolicyService(ExpiredDaysPolicy policy) : IExpiredDaysPolicyService
    {
        public ExpiredDaysPolicy GetForMonth(YearMonth month) => policy;

        public void Invalidate()
        {
        }
    }
}
