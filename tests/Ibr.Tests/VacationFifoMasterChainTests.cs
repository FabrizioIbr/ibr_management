using Ibr.Domain.Entities;
using Ibr.Infrastructure.Vacations;

namespace Ibr.Tests;

public sealed class VacationFifoMasterChainTests
{
    private static readonly DateOnly Cutoff = new(2026, 11, 15);

    [Fact]
    public void Master_chain_consumes_priority_then_normal_then_trunca()
    {
        var periods = new[]
        {
            Period(1, VacationBagType.Priority, 10m, VacationPeriodOrigin.Master, new DateOnly(2024, 1, 1)),
            Period(2, VacationBagType.Normal, 20m, VacationPeriodOrigin.Master, new DateOnly(2025, 1, 1)),
            Period(3, VacationBagType.Truncated, 5m, VacationPeriodOrigin.Master, new DateOnly(2026, 1, 1)),
            // Fila de Buk: no debe sumar cuando el empleado ya tiene ledger maestro.
            Period(4, VacationBagType.Normal, 100m, VacationPeriodOrigin.Api, new DateOnly(2024, 1, 1))
        };

        var requests = new[]
        {
            Request(1, new DateOnly(2026, 11, 1), 5m),   // histórico: no consume
            Request(2, new DateOnly(2026, 12, 1), 12m),  // 10 prioritaria + 2 normal
            Request(3, new DateOnly(2027, 1, 1), 20m)    // 18 normal + 2 trunca
        };

        var result = VacationFifoEngine.Compute(periods, requests, definitions: null, asOf: new DateOnly(2027, 1, 15), cutoff: Cutoff);

        Assert.Equal(32m, result.Consumed);
        Assert.Equal(0m, result.VencidaNet);
        Assert.Equal(3m, result.NormalNet);
        Assert.Equal(0m, result.Unallocated);
        Assert.Equal(10m, result.VencidaGenerated);
        Assert.Equal(25m, result.NormalGenerated);

        // Solo las filas maestras forman el ledger.
        Assert.Equal(3, result.Periods.Count);
        Assert.DoesNotContain(result.Periods, row => row.Period.PeriodId == 4);

        var priority = result.Periods.Single(row => row.Period.PeriodId == 1);
        Assert.True(priority.EsVencida);
        Assert.Equal(10m, priority.Consumed);
        Assert.Equal(0m, priority.Remaining);

        var normal = result.Periods.Single(row => row.Period.PeriodId == 2);
        Assert.False(normal.EsVencida);
        Assert.Equal(20m, normal.Consumed);
        Assert.Equal(0m, normal.Remaining);

        var trunca = result.Periods.Single(row => row.Period.PeriodId == 3);
        Assert.Equal(2m, trunca.Consumed);
        Assert.Equal(3m, trunca.Remaining);

        // La solicitud histórica no aparece en la trazabilidad.
        Assert.DoesNotContain(result.Allocations, allocation => allocation.Request?.VacationId == 1);
        var second = result.Allocations.Where(allocation => allocation.Request?.VacationId == 2).ToList();
        Assert.Equal(2, second.Count);
        Assert.Equal(1, second[0].Period.PeriodId);
        Assert.Equal(2, second[1].Period.PeriodId);
        Assert.All(second, allocation => Assert.True(allocation.EsPartida));
    }

    [Fact]
    public void Request_created_after_cutoff_counts_even_if_it_started_before()
    {
        var periods = new[]
        {
            Period(1, VacationBagType.Priority, 5m, VacationPeriodOrigin.Master, new DateOnly(2024, 1, 1))
        };

        var afterCutoffByCreation = Request(
            1,
            new DateOnly(2026, 11, 10),
            2m,
            requestedAt: new DateTime(2026, 11, 16, 9, 0, 0, DateTimeKind.Utc));

        var beforeCutoff = Request(
            2,
            new DateOnly(2026, 11, 10),
            3m,
            requestedAt: new DateTime(2026, 11, 14, 9, 0, 0, DateTimeKind.Utc));

        var result = VacationFifoEngine.Compute(
            periods,
            [afterCutoffByCreation, beforeCutoff],
            definitions: null,
            asOf: new DateOnly(2026, 12, 1),
            cutoff: Cutoff);

        Assert.Equal(2m, result.Consumed);
        Assert.Equal(3m, result.VencidaNet);
        Assert.Contains(result.Allocations, allocation => allocation.Request?.VacationId == 1);
        Assert.DoesNotContain(result.Allocations, allocation => allocation.Request?.VacationId == 2);
    }

    [Fact]
    public void Without_master_rows_the_engine_uses_buk_periods()
    {
        var periods = new[]
        {
            Period(1, VacationBagType.Normal, 10m, VacationPeriodOrigin.Api, new DateOnly(2025, 1, 1))
        };

        var result = VacationFifoEngine.Compute(
            periods,
            [Request(1, new DateOnly(2026, 12, 1), 5m)],
            definitions: null,
            asOf: new DateOnly(2026, 12, 15),
            cutoff: Cutoff);

        Assert.Equal(5m, result.Consumed);
        Assert.Equal(5m, result.NormalNet);
        Assert.Single(result.Periods);
    }

    [Fact]
    public void Master_state_without_master_periods_does_not_fall_back_to_buk()
    {
        var periods = new[]
        {
            Period(1, VacationBagType.Normal, 10m, VacationPeriodOrigin.Api, new DateOnly(2025, 1, 1))
        };

        var result = VacationFifoEngine.Compute(
            periods,
            requests: [],
            definitions: null,
            asOf: new DateOnly(2026, 12, 15),
            cutoff: Cutoff,
            hasMasterLedger: true);

        Assert.Empty(result.Periods);
        Assert.Equal(0m, result.NormalNet);
        Assert.Equal(0m, result.VencidaNet);
    }

    [Fact]
    public void Normal_fifo_splits_calendar_day_at_exact_fractional_period_balance()
    {
        var oldPeriod = Period(1, VacationBagType.Normal, 29.4167m, VacationPeriodOrigin.Api,
            new DateOnly(2025, 1, 1));
        var nextPeriod = Period(2, VacationBagType.Normal, 10m, VacationPeriodOrigin.Api,
            new DateOnly(2026, 1, 1));
        var previousConsumption = Request(1, new DateOnly(2026, 11, 1), 5m);
        var request = Request(2, new DateOnly(2026, 12, 1), 27m);

        var result = VacationFifoEngine.Compute(
            [oldPeriod, nextPeriod],
            [previousConsumption, request],
            definitions: null,
            asOf: new DateOnly(2026, 12, 31));
        var assignments = result.Allocations.Where(item => item.Request?.VacationId == 2).ToList();

        Assert.Equal(24.4167m, assignments.Where(item => item.Period.PeriodId == 1).Sum(item => item.Days));
        Assert.Equal(2.5833m, assignments.Where(item => item.Period.PeriodId == 2).Sum(item => item.Days));
        Assert.Equal(27m, assignments.Sum(item => item.Days));
        Assert.Equal(0m, result.Unallocated);
        Assert.All(result.Periods, item => Assert.True(item.Remaining >= 0m));
        var boundaryDay = new DateOnly(2026, 12, 25);
        Assert.Contains(assignments, item => item.Period.PeriodId == 1 && item.EndDate == boundaryDay);
        Assert.Contains(assignments, item => item.Period.PeriodId == 2 && item.StartDate == boundaryDay);
    }

    private static VacationPeriod Period(
        int id,
        string bag,
        decimal days,
        string origin,
        DateOnly start) => new()
    {
        PeriodId = id,
        EmployeeId = 1,
        PeriodStartDate = start,
        PeriodEndDate = start.AddYears(1).AddDays(-1),
        EarnedDays = days,
        IsProportional = bag == VacationBagType.Truncated,
        VacationDefinitionId = bag == VacationBagType.Priority
            ? VacationDefinition.DefinicionLegalesVencidasId
            : null,
        BagType = bag,
        Origin = origin,
        CreatedAt = new DateTime(2026, 11, 15, 0, 0, 0, DateTimeKind.Utc)
    };

    private static VacationRequest Request(
        int id,
        DateOnly start,
        decimal days,
        DateTime? requestedAt = null) => new()
    {
        VacationId = id,
        EmployeeId = 1,
        StartDate = start,
        EndDate = start.AddDays((int)days - 1),
        CalendarDays = days,
        WorkingDays = days,
        Status = "approved",
        RequestedAt = requestedAt ?? new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)
    };
}
