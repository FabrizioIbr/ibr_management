using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationPeriodRolloverTests : IAsyncLifetime
{
    private const int EmployeeId = 10;
    private const int RequestId = 100;
    private static readonly DateOnly HireDate = new(2026, 10, 21);
    private static readonly DateTime Now = new(2027, 10, 21, 12, 0, 0, DateTimeKind.Utc);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;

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
            DocumentNumber = "44440374",
            HireDate = HireDate,
            Status = "activo",
        });
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = RequestId,
            EmployeeId = EmployeeId,
            StartDate = new DateOnly(2027, 6, 1),
            EndDate = new DateOnly(2027, 6, 2),
            CalendarDays = 2m,
            WorkingDays = 2m,
            Status = "approved",
            RequestedAt = Now,
        });
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = EmployeeId,
            Period = "2026-2027",
            PeriodStartDate = HireDate,
            PeriodEndDate = HireDate.AddYears(1).AddDays(-1),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 0m,
            TakenDays = 2m,
            TruncatedDays = 30m,
            PendingBalance = 28m,
            IsCurrent = true,
            CalculatedAt = Now,
        });
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Truncas,
            Bag = VacationMovementBag.Truncas,
            Period = "2026-2027",
            Date = HireDate,
            Days = 30m,
            ReferenceType = VacationMovementReference.Cierre,
            Reason = "Truncas API",
            State = VacationMovementState.Vigente,
            CreatedBy = "API Buk",
            CreatedAt = Now,
        });
        var goce = new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = VacationMovementBag.Truncas,
            Period = "2026-2027",
            Date = new DateOnly(2027, 6, 1),
            Days = -2m,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = RequestId,
            Reason = "Goce de prueba",
            State = VacationMovementState.Vigente,
            CreatedBy = "tester",
            CreatedAt = Now,
        };
        _db.VacationMovements.Add(goce);
        await _db.SaveChangesAsync();

        _db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = RequestId,
            MovementId = goce.Id,
            Bag = VacationMovementBag.Truncas,
            Period = "2026-2027",
            Days = 2m,
            CreatedAt = Now,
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
    public async Task Al_cumplir_el_aniversario_las_truncas_pasan_a_ganadas_y_los_goces_a_legales()
    {
        var changed = await VacationPeriodRollover.ApplyAsync(
            _db, EmployeeId, new DateOnly(2027, 10, 21), Now);
        await _db.SaveChangesAsync();

        Assert.True(changed > 0);

        var rows = await _db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.EmployeeId == EmployeeId)
            .OrderBy(row => row.Period)
            .ToListAsync();

        var anterior = Assert.Single(rows, row => row.Period == "2026-2027");
        Assert.Equal(30m, anterior.EarnedDays);
        Assert.Equal(0m, anterior.TruncatedDays);
        Assert.Equal(2m, anterior.TakenDays);
        Assert.Equal(0m, anterior.AdvancedDays);
        Assert.Equal(28m, anterior.PendingBalance);

        var nuevo = Assert.Single(rows, row =>
            row.Period == "2027-2028" && row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(0m, nuevo.EarnedDays);
        Assert.Equal(0m, nuevo.TruncatedDays);
        Assert.Equal(new DateOnly(2027, 10, 21), nuevo.PeriodStartDate);
        Assert.Equal(new DateOnly(2028, 10, 20), nuevo.PeriodEndDate);

        // El periodo nuevo estrena también la fila estructural de vencidas.
        Assert.Single(rows, row =>
            row.Period == "2027-2028" && row.BagType == VacationLedgerCategory.LegalesVencidas);

        var truncas = Assert.Single(await _db.VacationMovements
            .Where(movement => movement.EmployeeId == EmployeeId
                               && movement.Period == "2026-2027"
                               && movement.Days > 0m)
            .ToListAsync());
        Assert.Equal(VacationMovementType.Devengo, truncas.Type);
        Assert.Equal(VacationMovementBag.Legales, truncas.Bag);
        Assert.Equal(30m, truncas.Days);

        var goce = Assert.Single(await _db.VacationMovements
            .Where(movement => movement.EmployeeId == EmployeeId
                               && movement.Type == VacationMovementType.Goce)
            .ToListAsync());
        Assert.Equal(VacationMovementBag.Legales, goce.Bag);

        var assignment = Assert.Single(await _db.VacationRequestAssignments
            .Where(item => item.VacationId == RequestId)
            .ToListAsync());
        Assert.Equal(VacationMovementBag.Legales, assignment.Bag);
    }

    [Fact]
    public async Task No_cierra_el_periodo_antes_del_aniversario()
    {
        await VacationPeriodRollover.ApplyAsync(
            _db, EmployeeId, new DateOnly(2027, 10, 20), Now);
        await _db.SaveChangesAsync();

        var row = await _db.LedgerFinales.SingleAsync(item => item.EmployeeId == EmployeeId);
        Assert.Equal(0m, row.EarnedDays);
        Assert.Equal(30m, row.TruncatedDays);

        Assert.Equal(1, await _db.VacationMovements.CountAsync(movement =>
            movement.EmployeeId == EmployeeId
            && movement.Type == VacationMovementType.Truncas
            && movement.Bag == VacationMovementBag.Truncas
            && movement.State == VacationMovementState.Vigente));

        var goce = await _db.VacationMovements.SingleAsync(movement =>
            movement.EmployeeId == EmployeeId && movement.Type == VacationMovementType.Goce);
        Assert.Equal(VacationMovementBag.Truncas, goce.Bag);
    }

    [Fact]
    public async Task El_cierre_es_idempotente()
    {
        await VacationPeriodRollover.ApplyAsync(_db, EmployeeId, new DateOnly(2027, 10, 21), Now);
        await _db.SaveChangesAsync();
        await VacationPeriodRollover.ApplyAsync(_db, EmployeeId, new DateOnly(2027, 10, 21), Now);
        await _db.SaveChangesAsync();

        Assert.Equal(2, await _db.VacationMovements.CountAsync(movement =>
            movement.EmployeeId == EmployeeId && movement.State == VacationMovementState.Vigente));
        Assert.Equal(1, await _db.VacationMovements.CountAsync(movement =>
            movement.EmployeeId == EmployeeId
            && movement.Type == VacationMovementType.Devengo
            && movement.Reason == "Cierre por aniversario"));
        // 2026-2027 Legales + el periodo nuevo con sus dos filas (Legales y Legales_Vencidas).
        Assert.Equal(3, await _db.LedgerFinales.CountAsync(row => row.EmployeeId == EmployeeId));
        Assert.Equal(1, await _db.LedgerFinales.CountAsync(row =>
            row.EmployeeId == EmployeeId
            && row.Period == "2027-2028"
            && row.BagType == VacationLedgerCategory.Legales));
        Assert.Equal(1, await _db.LedgerFinales.CountAsync(row =>
            row.EmployeeId == EmployeeId
            && row.Period == "2027-2028"
            && row.BagType == VacationLedgerCategory.LegalesVencidas));
    }
}
