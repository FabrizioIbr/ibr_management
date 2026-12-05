using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationC4EvidenceIncorporationTests
{
    private static readonly DateOnly AsOf = new(2026, 12, 4);

    [Fact]
    public async Task Incorpora_evidencia_exclusiva_de_C4_una_sola_vez_y_conserva_sus_datos()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        connection.CreateFunction("getutcdate", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(new Employee
        {
            EmployeeId = 9001,
            CompanyId = 2,
            FullName = "Evidencia C4",
            Email = "evidencia@ibr.test",
            HireDate = new DateOnly(2020, 1, 1),
            Status = "Activo",
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 9001,
            Period = "2024-2025",
            PeriodStartDate = new DateOnly(2024, 1, 1),
            PeriodEndDate = new DateOnly(2024, 12, 31),
            MaxUseDate = new DateOnly(2027, 12, 31),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            TakenDays = 20m,
            TruncatedDays = 2m,
            PendingBalance = 12m,
            Confidence = "Media",
            IsCurrent = true,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero));
        await VacationOfficialLedgerProjection.SynchronizeAsync(db, [9001], AsOf, clock);
        await VacationOfficialLedgerProjection.SynchronizeAsync(db, [9001], AsOf, clock);

        var evidence = await db.VacationMovements
            .Where(movement => movement.EmployeeId == 9001
                               && movement.PostingKey != null
                               && movement.PostingKey.StartsWith("C4Evidence:"))
            .ToListAsync();
        var movement = Assert.Single(evidence);
        Assert.Equal(12m, movement.Days);
        Assert.Equal("BUK:9001:2020-01-01", movement.VinculoLaboralId);
        Assert.Equal("Media", movement.Confidence);

        var row = await db.LedgerFinales.SingleAsync(item =>
            item.EmployeeId == 9001
            && item.Period == "2024-2025"
            && item.BagType == VacationLedgerCategory.Legales
            && item.IsCurrent);
        Assert.Equal(12m, row.PendingBalance);
        Assert.Equal(2m, row.TruncatedDays);
        Assert.Equal(new DateOnly(2027, 12, 31), row.MaxUseDate);
        Assert.Equal("Media", row.Confidence);
    }
}
