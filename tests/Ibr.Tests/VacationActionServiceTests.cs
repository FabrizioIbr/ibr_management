using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Acciones naturales: generan movimientos reales, devuelven una frase de efecto y respetan el
/// guard. Compra exige AcuerdoCompra; acumulados no crean bolsa ni mueven saldo.
/// </summary>
public sealed class VacationActionServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 15, 0, 0, TimeSpan.Zero);
    private const int EmployeeId = 10;

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private VacationMovementService _movements = null!;
    private VacationActionService _service = null!;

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
            HireDate = new DateOnly(2024, 10, 4),
            Status = "activo",
        });
        _db.AcuerdosCompra.Add(new AcuerdoCompra
        {
            Id = 1,
            EmployeeId = EmployeeId,
            PeriodoComprado = "2025-2026",
            DiasComprados = 15m,
            FechaDocumento = new DateOnly(2026, 7, 1),
            Estado = "Aprobado",
            CreatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var guard = new AllowAllWriteGuard();
        _movements = new VacationMovementService(new TestDbContextFactory(_options), guard, new FixedClock(Now));
        _service = new VacationActionService(new TestDbContextFactory(_options), _movements, guard);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Vencidos_mueve_dias_y_devuelve_frase()
    {
        var effect = await _service.RegistrarVencimientoAsync(new VacationExpireActionInput(
            EmployeeId, "2024-2025", 5m, new DateOnly(2026, 1, 1), "tester"));

        Assert.Contains("Se moverán 5 días de 2024-2025 a vencidas.", effect.Effect);

        var pair = await _db.VacationMovements.AsNoTracking()
            .Where(movement => movement.ReferenceType == VacationMovementReference.Vencimiento)
            .ToListAsync();
        Assert.Equal(2, pair.Count);
        Assert.Equal(-5m, pair.Single(movement => movement.Bag == VacationMovementBag.Legales).Days);
        Assert.Equal(5m, pair.Single(movement => movement.Bag == VacationMovementBag.LegalesVencidas).Days);
    }

    [Fact]
    public async Task Acumulados_marca_sin_cambiar_el_saldo()
    {
        await _service.RegistrarVencimientoAsync(new VacationExpireActionInput(
            EmployeeId, "2024-2025", 5m, new DateOnly(2026, 1, 1), "tester"));

        var effect = await _service.MarcarAcumuladosAsync(new VacationAccumulateActionInput(
            EmployeeId, "2024-2025", 5m, new DateOnly(2026, 1, 2), "tester"));

        Assert.Contains("no cambia el saldo", effect.Effect);
        var vencida = await _db.VacationMovements.AsNoTracking()
            .SingleAsync(movement => movement.Bag == VacationMovementBag.LegalesVencidas);
        Assert.True(vencida.EsAcumulada);
        Assert.Equal(1, await _db.VacationMovementAudits.CountAsync());
    }

    [Fact]
    public async Task Compra_exige_acuerdo_y_registra_compensacion_ligada()
    {
        var effect = await _service.RegistrarCompraAsync(new VacationPurchaseActionInput(
            EmployeeId, "2025-2026", 5m, new DateOnly(2026, 7, 1), 1, "tester"));

        Assert.Contains("acuerdo #1", effect.Effect);
        var compensation = await _db.VacationMovements.AsNoTracking()
            .SingleAsync(movement => movement.Type == VacationMovementType.Compensacion);
        Assert.Equal("Compra", compensation.ReferenceType);
        Assert.Equal(1, compensation.ReferenceId);
        Assert.Equal(-5m, compensation.Days);
    }

    [Fact]
    public async Task Compra_sin_acuerdo_se_rechaza()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarCompraAsync(new VacationPurchaseActionInput(
                EmployeeId, "2025-2026", 5m, new DateOnly(2026, 7, 1), 999, "tester")));

        Assert.Equal(0, await _db.VacationMovements.CountAsync());
    }

    [Fact]
    public async Task Corregir_ganadas_genera_devengo_y_ajuste_negativo()
    {
        var first = await _service.CorregirGanadasAsync(new VacationEarnedCorrectionActionInput(
            EmployeeId, "2025-2026", 30m, new DateOnly(2026, 1, 1), "tester"));

        Assert.Contains("de 0 a 30 días", first.Effect);
        var devengo = await _db.VacationMovements.AsNoTracking()
            .SingleAsync(movement => movement.Type == VacationMovementType.Devengo);
        Assert.Equal(30m, devengo.Days);

        var second = await _service.CorregirGanadasAsync(new VacationEarnedCorrectionActionInput(
            EmployeeId, "2025-2026", 25m, new DateOnly(2026, 1, 2), "tester"));

        Assert.Contains("de 30 a 25 días", second.Effect);
        var ajuste = await _db.VacationMovements.AsNoTracking()
            .SingleAsync(movement => movement.Type == VacationMovementType.Ajuste);
        Assert.Equal(-5m, ajuste.Days);
    }

    [Fact]
    public async Task Accion_bajo_suplantacion_se_deniega()
    {
        var guard = new DenyWriteGuard();
        var movements = new VacationMovementService(new TestDbContextFactory(_options), guard, new FixedClock(Now));
        var denied = new VacationActionService(new TestDbContextFactory(_options), movements, guard);

        await Assert.ThrowsAsync<ImpersonationWriteDeniedException>(() =>
            denied.RegistrarVencimientoAsync(new VacationExpireActionInput(
                EmployeeId, "2024-2025", 5m, new DateOnly(2026, 1, 1), "tester")));
    }
}
