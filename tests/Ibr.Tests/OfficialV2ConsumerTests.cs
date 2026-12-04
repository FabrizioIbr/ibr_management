using Ibr.Domain.Entities;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ibr.Tests;

public sealed class OfficialV2ConsumerTests
{
    [Fact]
    public void Disponibilidad_deduce_reservas_una_vez_y_conserva_truncas_y_AC_VN()
    {
        var input = VacationPlanningDataSource.Classify(
        [
            new LedgerBalanceRow(VacationLedgerCategory.Legales, 15m, 3m, 0m, 5m),
            new LedgerBalanceRow(VacationLedgerCategory.LegalesVencidas, 10m, 0m, 4m, 2m),
        ],
        ExpiredDaysPolicy.Carry);

        Assert.Equal(700, input.LegalCurrentCents);
        Assert.Equal(300, input.TruncasCurrentCents);
        Assert.Equal(400, input.LegalExpiredCents);
        Assert.Equal(400, input.AcumuladasExpiredCents);
        Assert.Equal(1800, AvailabilityCalculator.Calculate(input).UsableCents);
    }

    [Fact]
    public async Task Dashboard_no_usa_saldo_Buk_si_falta_movimiento_oficial_V2()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        connection.CreateFunction("getutcdate", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using (var seed = new IbrDbContext(options))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true });
            seed.Employees.Add(new Employee
            {
                EmployeeId = 10,
                CompanyId = 2,
                FullName = "Colaborador sin ledger",
                Email = "sin-ledger@example.test",
                Status = "activo",
                HireDate = new DateOnly(2020, 1, 1),
                SaldoActualBuk = 55m,
                SaldoLegalesVencidasBuk = 8m,
            });
            await seed.SaveChangesAsync();
        }

        var factory = new TestDbContextFactory(options);
        var provider = new ServiceCollection().BuildServiceProvider();
        var service = new VacationTeamService(
            factory,
            new TestSettings(),
            null!,
            new FixedClock(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero)),
            new MemoryCache(new MemoryCacheOptions()),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<VacationTeamService>.Instance,
            planningLedgerReader: new OfficialV2PlanningLedgerReader(
                new FixedClock(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero))));

        var balance = Assert.Single(await service.GetBalancesAsync(0, unrestricted: true));

        Assert.True(balance.RequiresAudit);
        Assert.Equal(0m, balance.DaysPending);
        Assert.Equal(0m, balance.DaysVencido);
    }

    private sealed class TestSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 30);

        public Task<VacationSettingsDto> SaveAsync(
            int alertDays,
            int criticalDays,
            CancellationToken cancellationToken = default) => Task.FromResult(Current);
    }
}
