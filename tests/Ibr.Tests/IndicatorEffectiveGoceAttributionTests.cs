using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Ibr.Infrastructure.Vacations.Indicators;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class IndicatorEffectiveGoceAttributionTests : IAsyncLifetime
{
    private static readonly DateOnly Today = new(2026, 12, 17);
    private static readonly YearMonth Cycle = new(2026, 12);

    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR" });
        db.Employees.Add(new Employee
        {
            EmployeeId = 6887, CompanyId = 2, FullName = "Caso de prueba",
            Email = "test@example.test", Status = "activo"
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Theory]
    [InlineData(2026, 11, 2, 2026, 11, 8, 7)]
    [InlineData(2026, 11, 23, 2026, 11, 30, 8)]
    public void Historical_reprocessing_is_not_attributed_to_december(
        int startYear, int startMonth, int startDay,
        int endYear, int endMonth, int endDay, decimal assignedDays)
    {
        var request = Request(31776,
            new DateOnly(startYear, startMonth, startDay), new DateOnly(endYear, endMonth, endDay));
        var allocations = Build([request], [Assignment(request.VacationId, assignedDays, new DateOnly(2026, 12, 14))]);

        Assert.Empty(allocations);
    }

    [Fact]
    public void V1_legacy_attribution_remains_based_on_its_original_accounting_date()
    {
        var request = Request(31776, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 8));

        var allocation = Assert.Single(IndicatorSnapshotService.BuildEffectiveAllocations(
            Cycle, Today, [Slice(20m)], [Assignment(request.VacationId, 7m, new DateOnly(2026, 12, 14))],
            [request], useRequestDates: false));

        Assert.Equal(new DateOnly(2026, 12, 14), allocation.EffectiveMovementDate);
        Assert.Equal(7m, allocation.Days);
    }

    [Fact]
    public void Request_crossing_cycle_start_counts_only_the_days_inside_the_cycle()
    {
        var request = Request(40001, new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 2));

        var allocation = Assert.Single(Build([request], [Assignment(request.VacationId, 3m, Today)]));

        Assert.Equal(new DateOnly(2026, 12, 1), allocation.AllocationStart);
        Assert.Equal(new DateOnly(2026, 12, 2), allocation.AllocationEnd);
        Assert.Equal(2m, allocation.Days);
        Assert.Null(allocation.EffectiveMovementDate);
    }

    [Fact]
    public void Partial_effective_consumption_is_prorated_over_the_requested_calendar_interval()
    {
        var request = Request(40002, new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 2));

        var allocation = Assert.Single(Build([request], [Assignment(request.VacationId, 1m, Today)]));

        Assert.Equal(1m * 2m / 3m, allocation.Days, 4);
    }

    [Fact]
    public void Fully_settled_account_keeps_its_effective_goce_attribution()
    {
        var request = Request(40003, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2));
        var zeroBalanceSlice = Slice(0m);

        var allocation = Assert.Single(IndicatorSnapshotService.BuildEffectiveAllocations(
            Cycle, Today, [zeroBalanceSlice], [Assignment(request.VacationId, 2m, Today)], [request]));

        Assert.Equal(2m, allocation.Days);
        var entry = IndicatorFunnelCalculator.Compute(new FunnelInput(
            Cycle, Today, [zeroBalanceSlice], [], [new FunnelRequest(request.VacationId,
                request.StartDate, request.EndDate, "approved", DateTime.UtcNow, false, null)], HorizonMonths: 3,
            Allocations: [allocation]));
        Assert.Equal(2m, entry.EjecutadoTotal);
    }

    [Fact]
    public async Task Effective_assignments_respect_reversal_and_reassignment_before_date_attribution()
    {
        const int vacationId = 40004;
        var request = Request(vacationId, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2));
        await using (var db = new IbrDbContext(_options))
        {
            db.VacationRequests.Add(request);
            var original = Movement(-2m, new DateOnly(2026, 12, 1));
            db.VacationMovements.Add(original);
            await db.SaveChangesAsync();
            var reversal = Movement(1m, new DateOnly(2026, 12, 14));
            reversal.ReversalOfMovementId = original.Id;
            var replacement = Movement(-1m, new DateOnly(2026, 12, 14));
            replacement.PreviousMovementId = original.Id;
            db.VacationMovements.AddRange(reversal, replacement);
            await db.SaveChangesAsync();
            db.VacationRequestAssignments.AddRange(
                AssignmentEntity(vacationId, original.Id, 2m),
                AssignmentEntity(vacationId, replacement.Id, 1m));
            await db.SaveChangesAsync();
        }

        IReadOnlyList<VacationEffectiveAssignmentRow> effective;
        await using (var db = new IbrDbContext(_options))
            effective = await VacationEffectiveAssignments.LoadAsync(db, [6887], goceOnly: true);

        Assert.Equal(2m, effective.Sum(item => item.Days));
        var allocations = Build([request], effective);
        Assert.Equal(2m, allocations.Sum(item => item.Days));
    }

    private static IReadOnlyList<FunnelAllocation> Build(
        IReadOnlyList<VacationRequest> requests,
        IReadOnlyList<VacationEffectiveAssignmentRow> assignments) =>
        IndicatorSnapshotService.BuildEffectiveAllocations(Cycle, Today,
            [Slice(20m)], assignments, requests);

    private static VacationRequest Request(int id, DateOnly start, DateOnly end) => new()
    {
        VacationId = id,
        EmployeeId = 6887,
        StartDate = start,
        EndDate = end,
        CalendarDays = end.DayNumber - start.DayNumber + 1,
        WorkingDays = end.DayNumber - start.DayNumber + 1,
        Status = "approved",
        EstadoMapeo = VacationRequestMapeoEstado.Mapeada
    };

    private static VacationEffectiveAssignmentRow Assignment(int vacationId, decimal days, DateOnly postingDate) =>
        new(1, 6887, vacationId, 1, "Legales", "2026-2027", days,
            "link-6887", "2026-2027", IdentidadCompleta: true)
        { MovementDate = postingDate };

    private static FifoSlice Slice(decimal days) => new(
        days, new DateOnly(2026, 12, 31), Period: "2026-2027", BagType: "Legales",
        LedgerId: 1, EmploymentLinkId: "link-6887", EarningPeriodId: "2026-2027");

    private static VacationMovement Movement(decimal days, DateOnly postingDate) => new()
    {
        EmployeeId = 6887,
        Type = VacationMovementType.Goce,
        Bag = VacationMovementBag.Legales,
        Period = "2026-2027",
        Date = postingDate,
        Days = days,
        State = VacationMovementState.Vigente,
        VinculoLaboralId = "link-6887",
        EarningPeriodId = "2026-2027"
    };

    private static VacationRequestAssignment AssignmentEntity(int vacationId, int movementId, decimal days) => new()
    {
        VacationId = vacationId,
        MovementId = movementId,
        Bag = "Legales",
        Period = "2026-2027",
        Days = days,
        VinculoLaboralId = "link-6887",
        EarningPeriodId = "2026-2027"
    };
}
