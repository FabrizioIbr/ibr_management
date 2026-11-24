using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>Lectura de referencia del LedgerFinal para la pestaña comparativa del paso 2.</summary>
public sealed class VacationLedgerReferenceServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 15, 0, 0, TimeSpan.Zero);
    private const int EmployeeId = 10;

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private VacationLedgerReferenceService _service = null!;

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
        _db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId,
            CompanyId = 2,
            FullName = "Jorge Minaya",
            Email = "minaya@example.test",
            HireDate = new DateOnly(2024, 10, 4),
            Status = "activo",
        });
        _db.LedgerFinales.AddRange(
            new VacationLedgerFinal
            {
                EmployeeId = EmployeeId,
                Period = "2025-2026",
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 30m,
                TakenDays = 16m,
                CompensatedDays = 15m,
                PendingBalance = -1m,
                CalculatedAt = Now.UtcDateTime,
                IsCurrent = true,
            },
            new VacationLedgerFinal
            {
                EmployeeId = EmployeeId,
                Period = "2024-2025",
                BagType = VacationLedgerCategory.LegalesVencidas,
                AccumulatedDays = 14m,
                PendingBalance = 14m,
                CalculatedAt = Now.UtcDateTime,
                IsCurrent = true,
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _service = new VacationLedgerReferenceService(new TestDbContextFactory(options));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Devuelve_filas_vigentes_del_ledger_para_referencia()
    {
        var reference = await _service.GetAsync(EmployeeId);

        Assert.Equal("Jorge Minaya", reference.FullName);
        Assert.Equal(2, reference.Rows.Count);

        var legales = reference.Rows.Single(row => row.Bag == VacationLedgerCategory.Legales);
        Assert.Equal(30m, legales.Ganadas);
        Assert.Equal(16m, legales.Tomadas);
        Assert.Equal(15m, legales.Compensadas);

        var vencidas = reference.Rows.Single(row => row.Bag == VacationLedgerCategory.LegalesVencidas);
        Assert.Equal(14m, vencidas.Acumuladas);
        Assert.Equal(14m, vencidas.SaldoPendiente);
    }
}
