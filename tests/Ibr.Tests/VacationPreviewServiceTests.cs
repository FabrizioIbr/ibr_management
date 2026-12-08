using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Vista previa en memoria: cambios aceptados, compra como compensación, sobreconsumo y sugerencias
/// FIFO recalculadas. No escribe en BD.
/// </summary>
public sealed class VacationPreviewServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 15, 0, 0, TimeSpan.Zero);
    private const int EmployeeId = 10;

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private VacationPreviewService _service = null!;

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
        _db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId,
            CompanyId = 2,
            FullName = "Jorge Minaya",
            Email = "minaya@example.test",
            DocumentType = "dni",
            DocumentNumber = "44440374",
            HireDate = new DateOnly(2024, 10, 4),
            Status = "activo"
        });
        _db.VacationRequests.AddRange(
            Request(100, new DateOnly(2026, 6, 22), 7m),
            Request(101, new DateOnly(2026, 8, 10), 9m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _service = new VacationPreviewService(new TestDbContextFactory(_options), new FixedClock(Now));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Preview_aplica_ganadas_compra_y_truncas()
    {
        var preview = await _service.PreviewAsync(new VacationPreviewInput(
            EmployeeId,
            [
                new VacationPreviewChangeInput(VacationPreviewChangeKind.Ganadas, "2025-2026", VacationMovementBag.Legales, 30m),
                new VacationPreviewChangeInput(VacationPreviewChangeKind.Compra, "2025-2026", VacationMovementBag.Legales, 15m),
                new VacationPreviewChangeInput(VacationPreviewChangeKind.Truncas, "2026-2027", VacationMovementBag.Truncas, 4.75m),
            ],
            []));

        var legales = preview.Rows.Single(row => row.Bag == VacationMovementBag.Legales && row.Period == "2025-2026");
        Assert.Equal(30m, legales.Ganadas);
        Assert.Equal(15m, legales.Compensadas);
        Assert.Equal(15m, legales.Saldo);

        var truncas = preview.Rows.Single(row => row.Bag == VacationMovementBag.Truncas);
        Assert.Equal(4.75m, truncas.Truncas);
        Assert.Equal(4.75m, truncas.Saldo);
    }

    [Fact]
    public async Task Preview_rechaza_compensacion_en_vencidas_sin_movimiento()
    {
        var preview = await _service.PreviewAsync(new VacationPreviewInput(
            EmployeeId,
            [new VacationPreviewChangeInput(VacationPreviewChangeKind.Compra, "2024-2025",
                VacationMovementBag.LegalesVencidas, 10m)],
            []));

        Assert.Contains(preview.Advertencias, warning => warning.Kind == "CompensacionInvalida");
        Assert.DoesNotContain(preview.Rows, row => row.Compensadas > 0m);
    }

    [Fact]
    public async Task Preview_marca_sobreconsumo_con_ganadas_mas_apertura()
    {
        var preview = await _service.PreviewAsync(new VacationPreviewInput(
            EmployeeId,
            [
                new VacationPreviewChangeInput(VacationPreviewChangeKind.Ganadas, "2025-2026", VacationMovementBag.Legales, 30m),
                new VacationPreviewChangeInput(VacationPreviewChangeKind.Compra, "2025-2026", VacationMovementBag.Legales, 15m),
            ],
            [
                new VacationPreviewAllocationInput(100, VacationMovementBag.Legales, "2025-2026", false, 7m),
                new VacationPreviewAllocationInput(101, VacationMovementBag.Legales, "2025-2026", false, 9m),
            ]));

        var legales = preview.Rows.Single(row => row.Bag == VacationMovementBag.Legales);
        Assert.Equal(16m, legales.Tomadas);
        Assert.Equal(31m, legales.Compensadas + legales.Tomadas);
        Assert.True(legales.Excede);
        Assert.Contains("supera Ganadas + Apertura", legales.MotivoExceso);
    }

    [Fact]
    public async Task Preview_sugiere_FIFO_sobre_los_saldos_previstos()
    {
        var preview = await _service.PreviewAsync(new VacationPreviewInput(
            EmployeeId,
            [new VacationPreviewChangeInput(VacationPreviewChangeKind.Ganadas, "2025-2026", VacationMovementBag.Legales, 30m)],
            []));

        var request = preview.Solicitudes.Single(item => item.VacationId == 100);
        Assert.NotEmpty(request.Sugerencias);
        Assert.Equal(VacationMovementBag.Legales, request.Sugerencias[0].Bag);
        Assert.Equal(7m, request.Sugerencias.Sum(item => item.Days));
    }

    [Fact]
    public async Task Preview_divide_el_dia_y_conserva_el_total_decimal_de_la_solicitud()
    {
        await _db.VacationRequests.ExecuteDeleteAsync();
        var start = new DateOnly(2026, 12, 1);
        _db.VacationRequests.Add(Request(200, start, 27m));
        _db.VacationMovements.AddRange(
            Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2025-2026", 29.4167m, new DateOnly(2026, 1, 1)),
            Movement(VacationMovementType.Goce, VacationMovementBag.Legales, "2025-2026", -5m, new DateOnly(2026, 2, 1)),
            Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2026-2027", 10m, new DateOnly(2026, 11, 1)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var preview = await _service.PreviewAsync(new VacationPreviewInput(EmployeeId, [], []));
        var suggestions = preview.Solicitudes.Single(item => item.VacationId == 200).Sugerencias;

        Assert.Equal(24.4167m, suggestions.Where(item => item.Period == "2025-2026").Sum(item => item.Days));
        Assert.Equal(2.5833m, suggestions.Where(item => item.Period == "2026-2027").Sum(item => item.Days));
        Assert.Equal(27.0000m, suggestions.Sum(item => item.Days));
    }

    private static VacationRequest Request(int id, DateOnly start, decimal days) => new()
    {
        VacationId = id,
        EmployeeId = EmployeeId,
        StartDate = start,
        EndDate = start.AddDays((int)days - 1),
        CalendarDays = days,
        WorkingDays = days,
        Status = "approved",
        RequestedAt = Now.UtcDateTime,
    };

    private static VacationMovement Movement(string type, string bag, string period, decimal days, DateOnly date) => new()
    {
        EmployeeId = EmployeeId,
        Type = type,
        Bag = bag,
        Period = period,
        Days = days,
        Date = date,
        State = VacationMovementState.Vigente,
        CreatedAt = Now.UtcDateTime,
    };
}
