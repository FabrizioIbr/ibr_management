using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationLedgerStabilizationTests
{
    [Fact]
    public async Task Onboarding_resuelve_C3_por_aniversario_y_es_idempotente()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var factory = new TestDbContextFactory(options);
        await using (var db = new IbrDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            db.Employees.Add(new Employee
            {
                EmployeeId = 7101, CompanyId = 2, FullName = "Onboarding aniversario",
                Email = "aniversario@ibr.test", HireDate = new DateOnly(2025, 12, 15), Status = "activo",
            });
            await db.SaveChangesAsync();
        }

        var movements = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
        var evidence = new[] { new BukEarnedVacation
        {
            VacationDefinitionId = 8, PeriodStartDate = "2026-01-01", EarnedAt = "2026-01-01",
            EarnedDays = 30m, Proportional = false,
        } };
        foreach (var _ in Enumerable.Range(0, 2))
        {
            await using var db = new IbrDbContext(options);
            var result = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                db, movements, 7101, evidence, new DateOnly(2026, 12, 15),
                new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc));
            Assert.True(result.Onboarded);
        }

        await using var verify = new IbrDbContext(options);
        var movement = await verify.VacationMovements.SingleAsync(row => row.EmployeeId == 7101);
        Assert.Equal("2025-2026", movement.EarningPeriodId);
        Assert.Equal("2025-2026", movement.Period);
        Assert.Equal(1, await verify.LedgerFinales.CountAsync(row =>
            row.EmployeeId == 7101 && row.IsCurrent && row.Period == "2025-2026"
            && row.BagType == VacationLedgerCategory.Legales));
    }

    [Fact]
    public async Task Onboarding_no_crea_periodos_si_C3_no_tiene_evidencia_valida()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var factory = new TestDbContextFactory(options);
        await using (var db = new IbrDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            db.Employees.Add(new Employee
            {
                EmployeeId = 7102, CompanyId = 2, FullName = "Onboarding sin C3",
                Email = "sin-c3@ibr.test", HireDate = new DateOnly(2025, 12, 15), Status = "activo",
            });
            await db.SaveChangesAsync();
        }

        await using (var db = new IbrDbContext(options))
        {
            var result = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                db, new VacationMovementService(factory, new AllowAllWriteGuard(), clock), 7102,
                [new BukEarnedVacation { PeriodStartDate = "2025-12-01", EarnedDays = 30m }],
                new DateOnly(2026, 12, 15), new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc));
            Assert.False(result.Onboarded);
            Assert.Contains("Sin evidencia earned_vacations válida", result.Kind);
        }

        await using var verify = new IbrDbContext(options);
        Assert.False(await verify.LedgerFinales.AnyAsync(row => row.EmployeeId == 7102));
        Assert.False(await verify.VacationMovements.AnyAsync(row => row.EmployeeId == 7102));
    }

    [Fact]
    public async Task Onboarding_crea_la_fila_vigente_aunque_exista_una_desactivada()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var factory = new TestDbContextFactory(options);

        await using (var db = new IbrDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            db.Employees.Add(new Employee
            {
                EmployeeId = 7100,
                CompanyId = 2,
                FullName = "Onboarding Test",
                Email = "onboarding@ibr.test",
                HireDate = new DateOnly(2025, 5, 1),
                Status = "activo",
            });
            db.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = 7100,
                Period = "2025-2026",
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 30m,
                PendingBalance = 30m,
                IsCurrent = false,
            });
            await db.SaveChangesAsync();
        }

        var movementService = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
        await using (var db = new IbrDbContext(options))
        {
            var result = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                db,
                movementService,
                7100,
                [new BukEarnedVacation
                {
                    VacationDefinitionId = 8,
                    PeriodStartDate = "2025-05-01",
                    EarnedDays = 30m,
                    Proportional = false,
                }],
                new DateOnly(2026, 12, 6),
                new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc));

            Assert.True(result.Onboarded);
        }

        await using (var verify = new IbrDbContext(options))
        {
            Assert.Equal(1, await verify.LedgerFinales.CountAsync(row =>
                row.EmployeeId == 7100
                && row.Period == "2025-2026"
                && row.BagType == VacationLedgerCategory.Legales
                && row.IsCurrent));
            Assert.Equal(1, await verify.LedgerFinales.CountAsync(row =>
                row.EmployeeId == 7100
                && row.Period == "2025-2026"
                && row.BagType == VacationLedgerCategory.Legales
                && !row.IsCurrent));
        }
    }
}
