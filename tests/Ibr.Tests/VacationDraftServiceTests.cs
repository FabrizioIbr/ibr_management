using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Ibr.Tests;

/// <summary>
/// Borradores de asignación: se persisten, no crean movimientos, respetan el guard y validan
/// días por solicitud y cuadre por celda.
/// </summary>
public sealed class VacationDraftServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 15, 0, 0, TimeSpan.Zero);
    private const int EmployeeId = 10;

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private VacationDraftService _service = null!;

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
            new VacationRequest
            {
                VacationId = 100,
                EmployeeId = EmployeeId,
                StartDate = new DateOnly(2026, 6, 22),
                EndDate = new DateOnly(2026, 6, 30),
                CalendarDays = 9m,
                WorkingDays = 9m,
                Status = "approved",
                RequestedAt = Now.UtcDateTime,
            },
            new VacationRequest
            {
                VacationId = 101,
                EmployeeId = EmployeeId,
                StartDate = new DateOnly(2026, 8, 10),
                EndDate = new DateOnly(2026, 8, 16),
                CalendarDays = 7m,
                WorkingDays = 7m,
                Status = "approved",
                RequestedAt = Now.UtcDateTime,
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Vacaciones:PriorizarLegales"] = "false",
                ["Vacaciones:PriorizarLegalesActivadoEl"] = ""
            }).Build();
        var proposal = new VacationFifoProposalService(
            new TestDbContextFactory(_options), configuration, new FixedClock(Now));
        var matrix = new VacationMatrixService(
            new TestDbContextFactory(_options), proposal, new FixedClock(Now));
        _service = new VacationDraftService(
            new TestDbContextFactory(_options), matrix, proposal, new AllowAllWriteGuard(), new FixedClock(Now));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Borrador_se_persiste_sin_crear_movimientos_y_no_marca_celda_nueva_como_descuadre()
    {
        var board = await _service.SaveAsync(new VacationDraftSaveInput(
            EmployeeId,
            "tester",
            [
                new VacationDraftLineInput(100, VacationMovementBag.Legales, "2025-2026", false, 9m),
                new VacationDraftLineInput(101, VacationMovementBag.Legales, "2025-2026", false, 7m),
            ]));

        Assert.Equal(2, board.Borrador.Count);
        Assert.Equal(2, await _db.VacationAssignmentDrafts.CountAsync());
        Assert.Equal(0, await _db.VacationMovements.CountAsync());

        var cell = Assert.Single(board.Celdas);
        Assert.Equal(0m, cell.Declarado);
        Assert.Equal(16m, cell.EnBorrador);
        Assert.Equal(0m, cell.Diferencia);
        Assert.True(cell.Cuadra);
        Assert.DoesNotContain(board.Advertencias, warning => warning.Kind == "CeldaNoCuadra");
    }

    [Fact]
    public async Task Celda_Adelantada_cuadra_contra_la_columna_Adelantadas()
    {
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = VacationMovementBag.Adelantada,
            Period = "2026-2027",
            Date = new DateOnly(2026, 8, 10),
            Days = -2m,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = 100,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var board = await _service.SaveAsync(new VacationDraftSaveInput(
            EmployeeId,
            "tester",
            [new VacationDraftLineInput(100, VacationMovementBag.Adelantada, "2026-2027", false, 2m)]));

        var cell = Assert.Single(board.Celdas, candidate =>
            candidate.Bag == VacationMovementBag.Adelantada && candidate.Period == "2026-2027");
        Assert.Equal(2m, cell.Declarado);
        Assert.Equal(2m, cell.EnBorrador);
        Assert.True(cell.Cuadra);
        Assert.DoesNotContain(board.Advertencias, warning => warning.Kind == "CeldaNoCuadra");
    }

    [Fact]
    public async Task Celda_con_declarado_y_borrador_distintos_sigue_siendo_descuadre()
    {
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = VacationMovementBag.Adelantada,
            Period = "2026-2027",
            Date = new DateOnly(2026, 8, 10),
            Days = -2m,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = 100,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var board = await _service.SaveAsync(new VacationDraftSaveInput(
            EmployeeId,
            "tester",
            [new VacationDraftLineInput(100, VacationMovementBag.Adelantada, "2026-2027", false, 1m)]));

        var cell = Assert.Single(board.Celdas, candidate =>
            candidate.Bag == VacationMovementBag.Adelantada && candidate.Period == "2026-2027");
        Assert.Equal(2m, cell.Declarado);
        Assert.Equal(1m, cell.EnBorrador);
        Assert.Equal(1m, cell.Diferencia);
        Assert.False(cell.Cuadra);
        Assert.Contains(board.Advertencias, warning => warning.Kind == "CeldaNoCuadra");
    }

    [Fact]
    public async Task Borrador_no_puede_superar_los_dias_de_la_solicitud()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.SaveAsync(new VacationDraftSaveInput(
                EmployeeId,
                "tester",
                [new VacationDraftLineInput(100, VacationMovementBag.Legales, "2025-2026", false, 10m)])));

        Assert.Contains("9", exception.Message);
        Assert.Equal(0, await _db.VacationAssignmentDrafts.CountAsync());
    }

    [Fact]
    public async Task Borrador_bajo_suplantacion_se_deniega()
    {
        var proposal = new VacationFifoProposalService(
            new TestDbContextFactory(_options),
            new ConfigurationBuilder().Build(),
            new FixedClock(Now));
        var matrix = new VacationMatrixService(new TestDbContextFactory(_options), proposal, new FixedClock(Now));
        var denied = new VacationDraftService(
            new TestDbContextFactory(_options), matrix, proposal, new DenyWriteGuard(), new FixedClock(Now));

        await Assert.ThrowsAsync<ImpersonationWriteDeniedException>(() =>
            denied.SaveAsync(new VacationDraftSaveInput(
                EmployeeId,
                "tester",
                [new VacationDraftLineInput(100, VacationMovementBag.Legales, "2025-2026", false, 9m)])));
    }

    [Fact]
    public async Task Limpiar_borrador_elimina_las_lineas()
    {
        await _service.SaveAsync(new VacationDraftSaveInput(
            EmployeeId,
            "tester",
            [new VacationDraftLineInput(100, VacationMovementBag.Legales, "2025-2026", false, 9m)]));

        var board = await _service.ClearAsync(EmployeeId, "tester");

        Assert.Empty(board.Borrador);
        Assert.Equal(0, await _db.VacationAssignmentDrafts.CountAsync());
    }
}
