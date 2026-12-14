using Ibr.Application.Remuneraciones;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationDashboardResolutionRegressionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Periodo_abierto_Buk_no_genera_diferencia_de_derecho()
    {
        const int employeeId = 9001;
        const string link = "BUK:9001:2020-01-01";
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => Now.UtcDateTime);
        connection.CreateFunction("sysutcdatetime", () => Now.UtcDateTime);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using (var db = new IbrDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            SeedBase(db);
            db.Employees.Add(Employee(employeeId, new DateOnly(2020, 1, 1)));
            db.PeriodosApiBuk.Add(Buk(employeeId, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), 30m));
            db.LedgerFinales.Add(Ledger(employeeId, "2026-2027", VacationLedgerCategory.Legales,
                new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), earned: 0m, truncated: 25m,
                pending: 25m, link: link));
            await db.SaveChangesAsync();
        }

        var service = new VacationManagementService(new TestDbContextFactory(options),
            new FixedClock(Now), new AllowAllWriteGuard(), new AllowHistoricalWriteGuard());
        var dashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());

        Assert.DoesNotContain(dashboard.Findings, row => row.EmployeeId == employeeId
            && row.Type == "Diferencia de derecho adquirido");
    }

    [Fact]
    public async Task Ventana_Buk_historica_anterior_al_ingreso_no_genera_hallazgo()
    {
        const int employeeId = 9002;
        const string link = "BUK:9002:2020-06-01";
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => Now.UtcDateTime);
        connection.CreateFunction("sysutcdatetime", () => Now.UtcDateTime);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using (var db = new IbrDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            SeedBase(db);
            db.Employees.Add(Employee(employeeId, new DateOnly(2020, 6, 1)));
            db.PeriodosApiBuk.Add(Buk(employeeId, new DateOnly(2019, 6, 1), new DateOnly(2020, 5, 31), 4m));
            db.LedgerFinales.Add(Ledger(employeeId, "2020-2021", VacationLedgerCategory.Legales,
                new DateOnly(2020, 6, 1), new DateOnly(2021, 5, 31), earned: 30m, truncated: 0m,
                pending: 30m, link: link));
            await db.SaveChangesAsync();
        }

        var service = new VacationManagementService(new TestDbContextFactory(options),
            new FixedClock(Now), new AllowAllWriteGuard(), new AllowHistoricalWriteGuard());
        var dashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());

        Assert.DoesNotContain(dashboard.Findings, row => row.EmployeeId == employeeId
            && row.Type == "Diferencia de derecho adquirido");
    }

    [Fact]
    public async Task Derecho_Buk_partido_suma_las_filas_del_mismo_periodo_sin_diferencia()
    {
        const int employeeId = 9003;
        const string link = "BUK:9003:2016-09-01";
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => Now.UtcDateTime);
        connection.CreateFunction("sysutcdatetime", () => Now.UtcDateTime);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using (var db = new IbrDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            SeedBase(db);
            db.Employees.Add(Employee(employeeId, new DateOnly(2016, 9, 1)));
            db.PeriodosApiBuk.AddRange(
                Buk(employeeId, new DateOnly(2017, 9, 1), new DateOnly(2018, 8, 31), 22m),
                Buk(employeeId, new DateOnly(2017, 8, 1), new DateOnly(2018, 7, 31), 8m));
            db.LedgerFinales.Add(Ledger(employeeId, "2017-2018", VacationLedgerCategory.Legales,
                new DateOnly(2017, 9, 1), new DateOnly(2018, 8, 31), earned: 30m, truncated: 0m,
                pending: 30m, link: link));
            await db.SaveChangesAsync();
        }

        var service = new VacationManagementService(new TestDbContextFactory(options),
            new FixedClock(Now), new AllowAllWriteGuard(), new AllowHistoricalWriteGuard());
        var dashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());

        Assert.DoesNotContain(dashboard.Findings, row => row.EmployeeId == employeeId
            && row.Type == "Diferencia de derecho adquirido");
    }

    private static void SeedBase(IbrDbContext db)
    {
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        db.VacationDefinitions.Add(new VacationDefinition
        {
            DefinitionId = 8, Code = "general", Name = "General", VacationTypeCode = "legales",
        });
    }

    private static Employee Employee(int employeeId, DateOnly hireDate) => new()
    {
        EmployeeId = employeeId, CompanyId = 2, FullName = $"Empleado {employeeId}",
        Email = $"{employeeId}@test.local", HireDate = hireDate, Status = "activo",
        DiasVacacionesAnuales = 30m,
    };

    private static VacationApiBuk Buk(int employeeId, DateOnly start, DateOnly end, decimal days) => new()
    {
        EmployeeId = employeeId, VacationDefinitionId = 8, PeriodStartDate = start, PeriodEndDate = end,
        EarnedDays = days, IsProportional = false, Compensated = false, SyncedAt = Now.UtcDateTime,
    };

    private static VacationLedgerFinal Ledger(int employeeId, string period, string bag,
        DateOnly start, DateOnly end, decimal earned, decimal truncated, decimal pending, string link) => new()
    {
        EmployeeId = employeeId, Period = period, BagType = bag,
        PeriodStartDate = start, PeriodEndDate = end, MaxUseDate = end.AddYears(1),
        EarnedDays = earned, TruncatedDays = truncated, PendingBalance = pending,
        IsCurrent = true, VinculoLaboralId = link, EarningPeriodId = period,
        Confidence = "Alta", CalculatedAt = Now.UtcDateTime,
    };
}
