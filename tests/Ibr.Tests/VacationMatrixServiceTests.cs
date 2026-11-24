using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Ibr.Tests;

/// <summary>
/// Matriz de solo lectura: columnas desde movimientos, Tomadas contrastadas con asignaciones y
/// bloque de calidad (Solapada/DiasInconsistentes). No escribe.
/// </summary>
public sealed class VacationMatrixServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 15, 0, 0, TimeSpan.Zero);
    private const int EmployeeId = 10;

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private VacationMatrixService _service = null!;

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
        await _db.SaveChangesAsync();

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Vacaciones:PriorizarLegales"] = "false",
                ["Vacaciones:PriorizarLegalesActivadoEl"] = ""
            }).Build();
        var proposal = new VacationFifoProposalService(
            new TestDbContextFactory(_options), configuration, new FixedClock(Now));

        _service = new VacationMatrixService(
            new TestDbContextFactory(_options), proposal, new FixedClock(Now));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Matriz_calcula_saldo_y_cuadra_tomadas_con_asignaciones()
    {
        var accrual = Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2025-2026",
            30m, D(2026, 1, 1));
        _db.VacationMovements.Add(accrual);

        var goce1 = Movement(VacationMovementType.Goce, VacationMovementBag.Legales, "2025-2026",
            -9m, D(2026, 6, 22));
        goce1.ReferenceType = VacationMovementReference.Solicitud;
        goce1.ReferenceId = 100;
        var goce2 = Movement(VacationMovementType.Goce, VacationMovementBag.Legales, "2025-2026",
            -7m, D(2026, 8, 10));
        goce2.ReferenceType = VacationMovementReference.Solicitud;
        goce2.ReferenceId = 101;
        _db.VacationMovements.AddRange(goce1, goce2);

        _db.VacationRequests.AddRange(Request(100, D(2026, 6, 22), 9m), Request(101, D(2026, 8, 10), 7m));
        await _db.SaveChangesAsync();

        _db.VacationRequestAssignments.AddRange(
            Assignment(100, goce1.Id, 9m),
            Assignment(101, goce2.Id, 7m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var matrix = await _service.GetMatrixAsync(EmployeeId);

        var row = Assert.Single(matrix.Rows);
        Assert.Equal("2025-2026", row.Period);
        Assert.Equal(VacationMovementBag.Legales, row.Bag);
        Assert.Equal(0m, row.Apertura);
        Assert.Equal(16m, row.Tomadas);
        Assert.Equal(14m, row.Saldo);
        Assert.Equal(16m, row.Asignado);
        Assert.Equal(0m, row.Diferencia);
        Assert.True(row.Cuadra);
        Assert.Equal(14m, matrix.TotalSaldo);
        Assert.Equal(0m, matrix.SinJustificar);
        Assert.Null(matrix.AperturaCutoff);
        Assert.False(row.Excede);
        Assert.Null(row.MotivoExceso);
    }

    [Fact]
    public async Task Apertura_cuenta_como_base_para_el_sobreconsumo()
    {
        var opening = Movement(VacationMovementType.Ajuste, VacationMovementBag.Legales, "2025-2026",
            30m, D(2026, 1, 1));
        opening.ReferenceType = VacationMovementReference.Apertura;
        var goce = Movement(VacationMovementType.Goce, VacationMovementBag.Legales, "2025-2026",
            -20m, D(2026, 6, 1));
        goce.ReferenceType = VacationMovementReference.Solicitud;
        goce.ReferenceId = 100;

        _db.VacationMovements.AddRange(opening, goce);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var matrix = await _service.GetMatrixAsync(EmployeeId);

        var row = Assert.Single(matrix.Rows);
        Assert.Equal(0m, row.Ganadas);
        Assert.Equal(30m, row.Apertura);
        Assert.Equal(20m, row.Tomadas);
        Assert.False(row.Excede);
        Assert.Null(row.MotivoExceso);
    }

    [Fact]
    public async Task Matriz_marca_en_rojo_cuando_consumo_supera_las_ganadas()
    {
        var accrual = Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2025-2026",
            30m, D(2026, 1, 1));
        var goce = Movement(VacationMovementType.Goce, VacationMovementBag.Legales, "2025-2026",
            -20m, D(2026, 6, 1));
        goce.ReferenceType = VacationMovementReference.Solicitud;
        goce.ReferenceId = 100;
        var compensation = Movement(VacationMovementType.Compensacion, VacationMovementBag.Legales,
            "2025-2026", -15m, D(2026, 7, 1));
        compensation.ReferenceType = "Compra";
        compensation.ReferenceId = 1;

        _db.VacationMovements.AddRange(accrual, goce, compensation);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var matrix = await _service.GetMatrixAsync(EmployeeId);

        var row = Assert.Single(matrix.Rows);
        Assert.Equal(-5m, row.Saldo);
        Assert.True(row.Excede);
        Assert.Contains("supera Ganadas + Apertura", row.MotivoExceso);
        Assert.Contains("35", row.MotivoExceso);
        Assert.Contains("30", row.MotivoExceso);
    }

    [Fact]
    public async Task Compra_se_registra_como_compensacion_y_no_como_devengo()
    {
        var opening = Movement(VacationMovementType.Ajuste, VacationMovementBag.Legales, "2025-2026",
            30m, D(2026, 1, 1));
        opening.ReferenceType = VacationMovementReference.Apertura;
        _db.VacationMovements.Add(opening);

        var compensation = Movement(VacationMovementType.Compensacion, VacationMovementBag.Legales, "2025-2026",
            -15m, D(2026, 7, 1));
        compensation.ReferenceType = "Compra";
        compensation.ReferenceId = 1;
        _db.VacationMovements.Add(compensation);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var matrix = await _service.GetMatrixAsync(EmployeeId);

        var row = Assert.Single(matrix.Rows);
        Assert.Equal(0m, row.Ganadas);
        Assert.Equal(15m, row.Compensadas);
        Assert.Equal(15m, row.Saldo);
    }

    [Fact]
    public async Task Matriz_reporta_solapadas_en_calidad_de_datos()
    {
        _db.VacationRequests.AddRange(
            Request(200, D(2026, 3, 1), 5m, D(2026, 3, 5)),
            Request(201, D(2026, 3, 4), 5m, D(2026, 3, 8)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var matrix = await _service.GetMatrixAsync(EmployeeId);

        Assert.Empty(matrix.Rows);
        Assert.Equal(2, matrix.Quality.Count(item => item.Kind == VacationProposalCaseKind.Solapada));
    }

    private VacationMovement Movement(string type, string bag, string period, decimal days, DateOnly date) => new()
    {
        EmployeeId = EmployeeId,
        Type = type,
        Bag = bag,
        Period = period,
        Date = date,
        Days = days,
        State = VacationMovementState.Vigente,
        CreatedAt = Now.UtcDateTime,
    };

    private VacationRequest Request(int id, DateOnly start, decimal days, DateOnly? end = null) => new()
    {
        VacationId = id,
        EmployeeId = EmployeeId,
        StartDate = start,
        EndDate = end ?? start,
        CalendarDays = days,
        WorkingDays = days,
        Status = "approved",
        RequestedAt = Now.UtcDateTime,
    };

    private VacationRequestAssignment Assignment(int vacationId, int movementId, decimal days) => new()
    {
        VacationId = vacationId,
        MovementId = movementId,
        Bag = VacationMovementBag.Legales,
        Period = "2025-2026",
        Days = days,
        CreatedAt = Now.UtcDateTime,
    };

    private static DateOnly D(int year, int month, int day) => new(year, month, day);
}



