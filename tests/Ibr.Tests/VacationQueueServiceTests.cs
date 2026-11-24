using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Ibr.Tests;

/// <summary>
/// Cola de conciliaciÃ³n: empleados con solicitudes sin Goce, sugerencia FIFO, estado y
/// comparaciÃ³n con el LedgerFinal (solo referencia).
/// </summary>
public sealed class VacationQueueServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 15, 0, 0, TimeSpan.Zero);
    private const int EmployeeId = 10;

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private VacationQueueService _service = null!;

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
            new Employee
            {
                EmployeeId = EmployeeId,
                CompanyId = 2,
                FullName = "Jorge Minaya",
                Email = "minaya@example.test",
                DocumentNumber = "44440374",
                HireDate = new DateOnly(2024, 10, 4),
                Status = "activo",
            },
            new Employee
            {
                EmployeeId = 11,
                CompanyId = 2,
                FullName = "Sin Solicitudes",
                Email = "sin@example.test",
                DocumentNumber = "30000011",
                HireDate = new DateOnly(2026, 1, 1),
                Status = "activo",
            });
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 16795,
            EmployeeId = EmployeeId,
            StartDate = new DateOnly(2026, 6, 22),
            EndDate = new DateOnly(2026, 6, 22),
            CalendarDays = 1m,
            WorkingDays = 1m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime,
        });
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = EmployeeId,
            Period = "2025-2026",
            BagType = VacationLedgerCategory.Legales,
            PendingBalance = 10m,
            CalculatedAt = Now.UtcDateTime,
            IsCurrent = true,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var configuration = new ConfigurationBuilder().Build();
        var factory = new TestDbContextFactory(options);
        var proposal = new VacationFifoProposalService(factory, configuration, new FixedClock(Now));
        _service = new VacationQueueService(factory, proposal, new FixedClock(Now));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Cola_incluye_empleado_con_solicitud_pendiente_y_compara_ledger()
    {
        var queue = await _service.GetQueueAsync(null);

        var item = Assert.Single(queue.Items);
        Assert.Equal(EmployeeId, item.EmployeeId);
        Assert.Equal(1, item.PendingRequests);
        Assert.Equal(VacationQueueState.PendienteMapeo, item.State);
        Assert.Equal(0m, item.CalculatedBalance);
        Assert.Equal(10m, item.HistoryBalance);
        Assert.Equal(-10m, item.Difference);
        Assert.Equal("2026-2027", item.CurrentPeriod);
        Assert.Empty(item.Requests);

        var requests = await _service.GetRequestsAsync(EmployeeId);
        var request = Assert.Single(requests);
        Assert.Equal("Sin sugerencia", request.Suggestion);
        Assert.True(request.RequiresReview);
    }

    [Fact]
    public async Task Cola_marca_mapeado_cuando_historico_coincide_con_movimientos()
    {
        _db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = EmployeeId,
                Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales,
                Period = "2025-2026",
                Date = new DateOnly(2026, 1, 1),
                Days = 30m,
                State = VacationMovementState.Vigente,
                CreatedAt = Now.UtcDateTime,
            },
            new VacationMovement
            {
                EmployeeId = EmployeeId,
                Type = VacationMovementType.Goce,
                Bag = VacationMovementBag.Legales,
                Period = "2025-2026",
                Date = new DateOnly(2026, 6, 22),
                Days = -1m,
                ReferenceType = VacationMovementReference.Solicitud,
                ReferenceId = 16795,
                State = VacationMovementState.Vigente,
                CreatedAt = Now.UtcDateTime,
            });
        await _db.SaveChangesAsync();

        var ledger = await _db.LedgerFinales.FirstAsync(row => row.EmployeeId == EmployeeId);
        ledger.EarnedDays = 30m;
        ledger.TakenDays = 1m;
        ledger.PendingBalance = 29m;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var queue = await _service.GetQueueAsync(null);

        var item = Assert.Single(queue.Items);
        Assert.Equal(VacationQueueState.Mapeado, item.State);
        Assert.Equal(0, item.PendingRequests);
        Assert.Equal(29m, item.CalculatedBalance);
        Assert.Equal(29m, item.HistoryBalance);
        Assert.Equal(0m, item.Difference);
    }
}

