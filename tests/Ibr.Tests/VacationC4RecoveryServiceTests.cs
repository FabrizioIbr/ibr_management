using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationC4RecoveryServiceTests
{
    private static readonly DateOnly AsOf = new(2026, 12, 4);
    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task Recuperacion_independiente_incorpora_evidencia_C4()
    {
        await using var connection = await OpenAsync();
        var options = Options(connection);
        await using (var db = new IbrDbContext(options))
        {
            await SeedAsync(db);
        }

        var service = new VacationC4RecoveryService(new TestDbContextFactory(options), Clock);
        var created = await service.RunAsync([9101], AsOf);

        Assert.True(created > 0);
        await using var verify = new IbrDbContext(options);
        Assert.True(await verify.VacationMovements.AnyAsync(movement =>
            movement.EmployeeId == 9101
            && movement.PostingKey != null
            && movement.PostingKey.StartsWith("C4Evidence:")));
    }

    [Fact]
    public async Task Proyeccion_ordinaria_no_incorpora_evidencia_C4()
    {
        await using var connection = await OpenAsync();
        var options = Options(connection);
        await using (var db = new IbrDbContext(options))
        {
            await SeedAsync(db);
        }

        await using (var db = new IbrDbContext(options))
        {
            await VacationOfficialLedgerProjection.SynchronizeAsync(db, [9101], AsOf, Clock);
        }

        await using var verify = new IbrDbContext(options);
        Assert.False(await verify.VacationMovements.AnyAsync(movement =>
            movement.EmployeeId == 9101
            && movement.PostingKey != null
            && movement.PostingKey.StartsWith("C4Evidence:")));
    }

    private static async Task<SqliteConnection> OpenAsync()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        connection.CreateFunction("getutcdate", () => DateTime.UtcNow);
        return connection;
    }

    private static DbContextOptions<IbrDbContext> Options(SqliteConnection connection) =>
        new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;

    private static async Task SeedAsync(IbrDbContext db)
    {
        await db.Database.EnsureCreatedAsync();
        var now = Clock.UtcStamp();
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(new Employee
        {
            EmployeeId = 9101,
            CompanyId = 2,
            FullName = "Recuperación C4",
            Email = "recuperacion@ibr.test",
            HireDate = new DateOnly(2020, 1, 1),
            Status = "activo",
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 9101,
            Period = "2024-2025",
            PeriodStartDate = new DateOnly(2024, 1, 1),
            PeriodEndDate = new DateOnly(2024, 12, 31),
            MaxUseDate = new DateOnly(2027, 12, 31),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            TakenDays = 5m,
            TruncatedDays = 2m,
            PendingBalance = 27m,
            Confidence = "Media",
            IsCurrent = true,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();
    }

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
