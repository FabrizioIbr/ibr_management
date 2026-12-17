using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ibr.Tests;

public sealed class VacationHistoryServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 15, 0, 0, TimeSpan.Zero);
    private const int EmployeeId = 10;

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private VacationHistoryService _service = null!;
    private VacationHistoryReprojectionService _reprojectionService = null!;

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
            HireDate = new DateOnly(2024, 10, 4),
            Status = "activo",
        });
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 1,
            EmployeeId = EmployeeId,
            StartDate = new DateOnly(2026, 6, 22),
            EndDate = new DateOnly(2026, 6, 30),
            CalendarDays = 9m,
            WorkingDays = 9m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime,
        });
        _db.LedgerFinales.AddRange(
            new VacationLedgerFinal
            {
                EmployeeId = EmployeeId,
                Period = "2024-2025",
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 30m,
                TakenDays = 20m,
                ExpiredDays = 10m,
                PendingBalance = 0m,
                IsCurrent = true,
                CalculatedAt = Now.UtcDateTime,
            },
            new VacationLedgerFinal
            {
                EmployeeId = EmployeeId,
                Period = "2025-2026",
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 30m,
                PendingBalance = 30m,
                IsCurrent = true,
                CalculatedAt = Now.UtcDateTime,
            });
        await _db.SaveChangesAsync();

        var goce = new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = VacationMovementBag.Legales,
            Period = "2024-2025",
            Date = new DateOnly(2026, 6, 22),
            Days = -10m,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = 1,
            State = VacationMovementState.Vigente,
            CreatedBy = "auditor@example.test",
            CreatedAt = Now.UtcDateTime,
        };
        _db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = EmployeeId,
                Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales,
                Period = "2024-2025",
                Date = new DateOnly(2026, 1, 1),
                Days = 30m,
                State = VacationMovementState.Vigente,
                CreatedAt = Now.UtcDateTime,
            },
            goce,
            new VacationMovement
            {
                EmployeeId = EmployeeId,
                Type = VacationMovementType.Vencimiento,
                Bag = VacationMovementBag.Legales,
                Period = "2024-2025",
                Date = new DateOnly(2026, 1, 2),
                Days = -20m,
                ReferenceType = VacationMovementReference.Vencimiento,
                ReferenceId = 1,
                State = VacationMovementState.Vigente,
                CreatedAt = Now.UtcDateTime,
            },
            new VacationMovement
            {
                EmployeeId = EmployeeId,
                Type = VacationMovementType.Vencimiento,
                Bag = VacationMovementBag.LegalesVencidas,
                Period = "2024-2025",
                Date = new DateOnly(2026, 1, 2),
                Days = 20m,
                ReferenceType = VacationMovementReference.Vencimiento,
                ReferenceId = 1,
                State = VacationMovementState.Vigente,
                EsAcumulada = true,
                CreatedAt = Now.UtcDateTime,
            },
            new VacationMovement
            {
                EmployeeId = EmployeeId,
                Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales,
                Period = "2025-2026",
                Date = new DateOnly(2026, 1, 3),
                Days = 30m,
                State = VacationMovementState.Vigente,
                CreatedAt = Now.UtcDateTime,
            },
            new VacationMovement
            {
                EmployeeId = EmployeeId,
                Type = VacationMovementType.Compensacion,
                Bag = VacationMovementBag.Legales,
                Period = "2025-2026",
                Date = new DateOnly(2026, 1, 4),
                Days = -15m,
                State = VacationMovementState.Vigente,
                CreatedAt = Now.UtcDateTime,
            });
        await _db.SaveChangesAsync();

        _db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = 1,
            MovementId = goce.Id,
            Bag = VacationMovementBag.Legales,
            Period = "2024-2025",
            Days = 10m,
            CreatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _service = new VacationHistoryService(
            new TestDbContextFactory(options),
            new AllowAllWriteGuard(),
            new FixedClock(Now),
            NullLogger<VacationHistoryService>.Instance);
        _reprojectionService = new VacationHistoryReprojectionService(
            new TestDbContextFactory(options),
            _service,
            new FixedClock(Now),
            NullLogger<VacationHistoryReprojectionService>.Instance);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public void Sense_acepta_consumo_durante_devengo_y_deficit_reconocido_sin_doble_restar_adelantadas()
    {
        var accrual = new VacationLedgerProjectionRow(
            "2026-2027", VacationLedgerCategory.Legales,
            Ganadas: 0m, Tomadas: 5m, Compensadas: 0m, Adelantadas: 0m,
            Vencidas: 0m, Truncas: 28.08m, Acumuladas: 0m, Saldo: 23.08m);
        var negative = accrual with { Truncas = 0m, Saldo = -5m };

        VacationHistoryService.EnsureProjectionHasSense([accrual, negative]);
    }

    [Fact]
    public void Sense_rechaza_adelantadas_mayores_al_consumo_bruto()
    {
        var inconsistent = new VacationLedgerProjectionRow(
            "2026-2027", VacationLedgerCategory.Legales,
            Ganadas: 0m, Tomadas: 5m, Compensadas: 0m, Adelantadas: 5.01m,
            Vencidas: 0m, Truncas: 28m, Acumuladas: 0m, Saldo: 23m);

        Assert.Throws<InvalidOperationException>(() =>
            VacationHistoryService.EnsureProjectionHasSense([inconsistent]));
    }

    [Fact]
    public async Task Superpone_el_historico_con_la_realidad_de_los_movimientos()
    {
        var result = await _service.SuperponerAsync(EmployeeId, "auditor@example.test");

        Assert.Equal(EmployeeId, result.EmployeeId);
        Assert.Equal(35m, result.Saldo);
        Assert.Equal(1, result.RowsCreated);
        Assert.Equal(2, result.RowsUpdated);
        Assert.Equal(0, result.RowsRetired);

        var rows = await _db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.EmployeeId == EmployeeId && row.IsCurrent)
            .ToListAsync();

        var legales2024 = Assert.Single(rows, row =>
            row.Period == "2024-2025" && row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(30m, legales2024.EarnedDays);
        Assert.Equal(10m, legales2024.TakenDays);
        Assert.Equal(20m, legales2024.ExpiredDays);
        Assert.Equal(0m, legales2024.PendingBalance);

        var vencidas2024 = Assert.Single(rows, row =>
            row.Period == "2024-2025" && row.BagType == VacationLedgerCategory.LegalesVencidas);
        Assert.Equal(20m, vencidas2024.AccumulatedDays);
        Assert.Equal(20m, vencidas2024.PendingBalance);

        var legales2025 = Assert.Single(rows, row =>
            row.Period == "2025-2026" && row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(30m, legales2025.EarnedDays);
        Assert.Equal(15m, legales2025.CompensatedDays);
        Assert.Equal(15m, legales2025.PendingBalance);

        var projection = VacationLedgerProjector.Build(
            await _db.VacationMovements.AsNoTracking()
                .Where(movement => movement.EmployeeId == EmployeeId)
                .ToListAsync());
        Assert.True(VacationLedgerProjector.Matches(projection, rows));
    }

    [Fact]
    public async Task Superpone_por_la_ruta_oficial_goces_multidimensionales_revertidos_y_aprobaciones_futuras()
    {
        var linkId = "BUK:10:2024-10-04";
        _db.VacationRequests.AddRange(
            new VacationRequest
            {
                VacationId = 2,
                EmployeeId = EmployeeId,
                StartDate = new DateOnly(2026, 10, 1),
                EndDate = new DateOnly(2026, 10, 2),
                CalendarDays = 2m,
                WorkingDays = 2m,
                Status = "approved",
                RequestedAt = Now.UtcDateTime,
            },
            new VacationRequest
            {
                VacationId = 3,
                EmployeeId = EmployeeId,
                StartDate = new DateOnly(2026, 12, 20),
                EndDate = new DateOnly(2026, 12, 22),
                CalendarDays = 3m,
                WorkingDays = 3m,
                Status = "approved",
                RequestedAt = Now.UtcDateTime,
            });
        var accrual = new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Devengo,
            Bag = VacationMovementBag.Legales,
            Period = "2026-2027",
            EarningPeriodId = "2026-2027",
            VinculoLaboralId = linkId,
            Date = new DateOnly(2026, 10, 1),
            Days = 30m,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
        };
        var original = new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = null,
            Period = null,
            Date = new DateOnly(2026, 10, 1),
            Days = -8m,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = 2,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
        };
        _db.VacationMovements.AddRange(accrual, original);
        await _db.SaveChangesAsync();

        var reversal = new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = null,
            Period = null,
            Date = original.Date,
            Days = 8m,
            ReferenceType = original.ReferenceType,
            ReferenceId = original.ReferenceId,
            ReversalOfMovementId = original.Id,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
        };
        var replacement = new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = VacationMovementBag.Legales,
            Period = "2026-2027",
            EarningPeriodId = "2026-2027",
            VinculoLaboralId = linkId,
            Date = new DateOnly(2026, 10, 1),
            Days = -2m,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = 2,
            PreviousMovementId = original.Id,
            PostingKey = "FIFORepair:test:2",
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
        };
        _db.VacationMovements.AddRange(reversal, replacement);
        await _db.SaveChangesAsync();
        _db.VacationRequestAssignments.AddRange(
            new VacationRequestAssignment
            {
                VacationId = 2,
                MovementId = original.Id,
                Bag = VacationMovementBag.Legales,
                Period = "2024-2025",
                Days = 6m,
                VinculoLaboralId = linkId,
                EarningPeriodId = "2024-2025",
                CreatedAt = Now.UtcDateTime,
            },
            new VacationRequestAssignment
            {
                VacationId = 2,
                MovementId = original.Id,
                Bag = VacationMovementBag.Legales,
                Period = "2025-2026",
                Days = 2m,
                VinculoLaboralId = linkId,
                EarningPeriodId = "2025-2026",
                CreatedAt = Now.UtcDateTime,
            },
            new VacationRequestAssignment
            {
                VacationId = 2,
                MovementId = replacement.Id,
                Bag = VacationMovementBag.Legales,
                Period = "2026-2027",
                Days = 2m,
                VinculoLaboralId = linkId,
                EarningPeriodId = "2026-2027",
                CreatedAt = Now.UtcDateTime,
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await _reprojectionService.ReprojectAsync([EmployeeId], "admin@example.test");

        var employeeResult = Assert.Single(result.Employees);
        Assert.True(employeeResult.Succeeded, employeeResult.Error);
        Assert.Equal(EmployeeId, employeeResult.EmployeeId);
        var current = await _db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == EmployeeId && row.IsCurrent)
            .ToListAsync();
        var currentLegal = Assert.Single(current, row =>
            row.Period == "2026-2027" && row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(30m, currentLegal.EarnedDays);
        Assert.Equal(2m, currentLegal.TakenDays);
        Assert.Equal(28m, currentLegal.PendingBalance);
    }
}
