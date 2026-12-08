using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// El goce efectivo debe ignorar las asignaciones de un movimiento totalmente revertido y
/// descontar solo los días revertidos en un reverso parcial. La fila histórica no se elimina.
/// </summary>
public sealed class VacationEffectiveAssignmentsTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);
    private const int EmployeeId = 30001;

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private DbContextOptions<IbrDbContext> _options = null!;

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
            FullName = "Consumo efectivo",
            Email = "consumo@example.test",
            HireDate = new DateOnly(2020, 1, 1),
            Status = "activo",
        });
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = EmployeeId,
            Period = "2025-2026",
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            PendingBalance = 30m,
            EarningPeriodId = "2025-2026",
            VinculoLaboralId = "BUK:30001:2020-01-01",
            IsCurrent = true,
            CalculatedAt = Now.UtcDateTime,
        });
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 500,
            EmployeeId = EmployeeId,
            StartDate = new DateOnly(2025, 1, 5),
            EndDate = new DateOnly(2025, 1, 8),
            CalendarDays = 4m,
            WorkingDays = 4m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Movimiento_revertido_y_reemplazo_producen_solo_cuatro_dias_efectivos()
    {
        var original = Goce(EmployeeId, -3m, "2025-2026");
        _db.VacationMovements.Add(original);
        await _db.SaveChangesAsync();
        var reversal = Goce(EmployeeId, 3m, "2025-2026");
        reversal.ReversalOfMovementId = original.Id;
        var replacement = Goce(EmployeeId, -4m, "2025-2026");
        _db.VacationMovements.AddRange(reversal, replacement);
        await _db.SaveChangesAsync();

        _db.VacationRequestAssignments.AddRange(
            Assignment(EmployeeId, original.Id, 3m),
            Assignment(EmployeeId, replacement.Id, 4m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var effective = await VacationEffectiveAssignments.LoadAsync(_db, [EmployeeId]);
        var single = Assert.Single(effective);
        Assert.Equal(replacement.Id, single.MovementId);
        Assert.Equal(4m, single.Days);

        var movements = await _db.VacationMovements.AsNoTracking()
            .Where(movement => movement.EmployeeId == EmployeeId)
            .ToListAsync();
        var projection = VacationLedgerProjector.Build(movements, effective.ToAllocations());
        Assert.Equal(4m, projection.Single(row => row.BagType == VacationLedgerCategory.Legales).Tomadas);
    }

    [Fact]
    public async Task Reverso_parcial_conserva_unicamente_los_dias_correspondientes()
    {
        var original = Goce(EmployeeId, -4m, "2025-2026");
        _db.VacationMovements.Add(original);
        await _db.SaveChangesAsync();
        var reversal = Goce(EmployeeId, 1m, "2025-2026");
        reversal.ReversalOfMovementId = original.Id;
        _db.VacationMovements.Add(reversal);
        await _db.SaveChangesAsync();

        _db.VacationRequestAssignments.Add(Assignment(EmployeeId, original.Id, 4m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var effective = await VacationEffectiveAssignments.LoadAsync(_db, [EmployeeId]);

        Assert.Equal(3m, Assert.Single(effective).Days);
    }

    [Fact]
    public async Task Goce_de_30_dias_se_distribuye_por_asignaciones_efectivas_28_y_2()
    {
        var movement = Goce(EmployeeId, -30m, "2025-2026");
        _db.VacationMovements.Add(movement);
        await _db.SaveChangesAsync();
        _db.VacationRequestAssignments.AddRange(
            new VacationRequestAssignment
            {
                VacationId = 500, MovementId = movement.Id, Bag = VacationMovementBag.Legales,
                Period = "2025-2026", EarningPeriodId = "2025-2026", Days = 28m,
                VinculoLaboralId = "BUK:30001:2020-01-01", CreatedAt = Now.UtcDateTime,
            },
            new VacationRequestAssignment
            {
                VacationId = 500, MovementId = movement.Id, Bag = VacationMovementBag.Legales,
                Period = "2026-2027", EarningPeriodId = "2026-2027", Days = 2m,
                VinculoLaboralId = "BUK:30001:2020-01-01", CreatedAt = Now.UtcDateTime,
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var effective = await VacationEffectiveAssignments.LoadAsync(_db, [EmployeeId]);

        Assert.Equal(30m, effective.Sum(row => row.Days));
        Assert.Equal(28m, effective.Single(row => row.Period == "2025-2026").Days);
        Assert.Equal(2m, effective.Single(row => row.Period == "2026-2027").Days);
    }

    [Fact]
    public async Task Asignaciones_de_vinculos_distintos_conservan_su_identidad()
    {
        const string oldVinculo = "BUK:30001:2020-01-01";
        const string newVinculo = "BUK:30001:2026-12-02";
        var first = Goce(EmployeeId, -2m, "2025-2026", vinculo: oldVinculo);
        var second = Goce(EmployeeId, -3m, "2025-2026", vinculo: newVinculo);
        _db.VacationMovements.AddRange(first, second);
        await _db.SaveChangesAsync();

        _db.VacationRequestAssignments.AddRange(
            Assignment(EmployeeId, first.Id, 2m, oldVinculo),
            Assignment(EmployeeId, second.Id, 3m, newVinculo));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var effective = await VacationEffectiveAssignments.LoadAsync(_db, [EmployeeId]);

        Assert.Contains(effective, row => row.VinculoLaboralId == oldVinculo && row.Days == 2m);
        Assert.Contains(effective, row => row.VinculoLaboralId == newVinculo && row.Days == 3m);
    }

    [Fact]
    public async Task Nuevas_asignaciones_incluyen_vinculo_y_periodo_de_devengo()
    {
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Devengo,
            Bag = VacationMovementBag.Legales,
            Period = "2025-2026",
            EarningPeriodId = "2025-2026",
            VinculoLaboralId = "BUK:30001:2020-01-01",
            Date = new DateOnly(2025, 6, 1),
            Days = 10m,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
            PostingKey = "Test:30001:Devengo",
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var service = new VacationMovementService(
            new TestDbContextFactory(_options), new AllowAllWriteGuard(), new FixedClock(Now));
        var input = new VacationAssignedGoceInput(
            EmployeeId,
            500,
            new DateOnly(2026, 1, 5),
            "BUK:30001:2020-01-01",
            "2025-2026",
            "Test:Goce:500",
            4m,
            [new VacationAssignedGoceAllocation(VacationMovementBag.Legales, "2025-2026", 4m)]);

        await service.RegistrarGoceAsignadoAsync(input);
        await service.RegistrarGoceAsignadoAsync(input);

        var assignment = Assert.Single(await _db.VacationRequestAssignments
            .AsNoTracking()
            .Where(item => item.VacationId == 500)
            .ToListAsync());
        Assert.Equal("BUK:30001:2020-01-01", assignment.VinculoLaboralId);
        Assert.Equal("2025-2026", assignment.EarningPeriodId);
        Assert.Equal("2025-2026", assignment.Period);
        Assert.Equal(VacationMovementBag.Legales, assignment.Bag);
        Assert.NotEqual(0, assignment.MovementId);
    }

    [Fact]
    public async Task Simulador_lee_asignaciones_efectivas_en_SQLite_y_no_persiste_cambios()
    {
        const string link = "BUK:30001:2020-01-01";
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Devengo,
            Bag = VacationMovementBag.Legales,
            Period = "2025-2026",
            EarningPeriodId = "2025-2026",
            VinculoLaboralId = link,
            Date = new DateOnly(2025, 1, 1),
            Days = 30m,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
            PostingKey = "Simulation:Right:1",
        });
        var goce = Goce(EmployeeId, -4m, "2025-2026");
        _db.VacationMovements.Add(goce);
        await _db.SaveChangesAsync();
        _db.VacationRequestAssignments.AddRange(
            new VacationRequestAssignment
            {
                VacationId = 500, MovementId = goce.Id, Bag = VacationMovementBag.Legales,
                Period = "2025-2026", EarningPeriodId = "2025-2026", Days = 3m,
                VinculoLaboralId = link, CreatedAt = Now.UtcDateTime,
            },
            new VacationRequestAssignment
            {
                VacationId = 500, MovementId = goce.Id, Bag = VacationMovementBag.Legales,
                Period = "2026-2027", EarningPeriodId = "2026-2027", Days = 1m,
                VinculoLaboralId = link, CreatedAt = Now.UtcDateTime,
            });
        await _db.SaveChangesAsync();
        var movementCount = await _db.VacationMovements.CountAsync();
        var assignmentCount = await _db.VacationRequestAssignments.CountAsync();
        _db.ChangeTracker.Clear();

        var service = new VacationLedgerRegularizationSimulationService(new TestDbContextFactory(_options));
        var result = await service.SimulateAsync(
            EmployeeId,
            [new VacationRegularizationRightTarget("2025-2026", 30m, link, "2025-2026", true, true)],
            [new VacationRegularizationRequestTarget(
                500, goce.Id, 4m, link, "2025-2026", true, true,
                [
                    new VacationRegularizationAssignmentTarget(VacationMovementBag.Legales, "2025-2026", 3m),
                    new VacationRegularizationAssignmentTarget(VacationMovementBag.Legales, "2026-2027", 1m),
                ])]);

        Assert.Equal("Correcto", result.Status);
        Assert.Empty(result.MovementProposals);
        Assert.Equal(movementCount, await _db.VacationMovements.CountAsync());
        Assert.Equal(assignmentCount, await _db.VacationRequestAssignments.CountAsync());
    }

    private static VacationMovement Goce(
        int employeeId,
        decimal days,
        string period,
        string? vinculo = "BUK:30001:2020-01-01") =>
        new()
        {
            EmployeeId = employeeId,
            Type = VacationMovementType.Goce,
            Bag = null,
            Period = null,
            EarningPeriodId = period,
            VinculoLaboralId = vinculo,
            Date = new DateOnly(2026, 12, 4),
            Days = days,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = 500,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
            PostingKey = $"Test:{Guid.NewGuid():N}",
        };

    private static VacationRequestAssignment Assignment(
        int employeeId,
        int movementId,
        decimal days,
        string vinculo = "BUK:30001:2020-01-01") =>
        new()
        {
            VacationId = 500,
            MovementId = movementId,
            Bag = VacationMovementBag.Legales,
            Period = "2025-2026",
            Days = days,
            VinculoLaboralId = vinculo,
            EarningPeriodId = "2025-2026",
            CreatedAt = Now.UtcDateTime,
        };
}
