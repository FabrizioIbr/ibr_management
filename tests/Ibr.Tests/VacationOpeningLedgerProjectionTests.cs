using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Vacations;

namespace Ibr.Tests;

public sealed class VacationOpeningLedgerProjectionTests
{
    private static readonly DateOnly AsOf = new(2026, 12, 4);

    [Fact]
    public void Jenni_6761_proyecta_4_mas_30_mas_21_75_y_clasifica_vencido_y_trunca()
    {
        var rows = WithReservations(JenniRows());
        var projection = VacationOpeningLedgerProjection.Map(
            rows,
            new Dictionary<int, DateOnly?> { [6761] = new DateOnly(2019, 2, 4) },
            new Dictionary<int, decimal>(),
            AsOf);

        var period2024 = projection.Single(row => row.Period == "2024-2025");
        var period2025 = projection.Single(row => row.Period == "2025-2026");
        var period2026 = projection.Single(row => row.Period == "2026-2027");

        Assert.Equal(new DateOnly(2024, 2, 4), period2024.PeriodStartDate);
        Assert.Equal(new DateOnly(2025, 2, 3), period2024.PeriodEndDate);
        Assert.Equal(new DateOnly(2026, 2, 3), period2024.MaxUseDate);
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, period2024.BagType);
        Assert.Equal(4m, period2024.PendingBalance);

        Assert.Equal(VacationLedgerCategory.Legales, period2025.BagType);
        Assert.Equal(30m, period2025.PendingBalance);
        Assert.Equal(new DateOnly(2027, 2, 3), period2025.MaxUseDate);

        Assert.Equal(VacationLedgerCategory.Legales, period2026.BagType);
        Assert.Equal(21.75m, period2026.PendingBalance);
        Assert.Equal(24.75m, period2026.TruncatedDays);

        Assert.Equal(55.75m, projection.Sum(row => row.PendingBalance));

        var buckets = VacationPlanningDataSource.Classify(ToLedgerRows(projection), ExpiredDaysPolicy.Carry);
        Assert.Equal(30m, PlanningCents.ToDays(buckets.LegalCurrentCents));
        Assert.Equal(21.75m, PlanningCents.ToDays(buckets.TruncasCurrentCents));
        Assert.Equal(4m, PlanningCents.ToDays(buckets.LegalExpiredCents));
        Assert.Equal(55.75m, PlanningCents.ToDays(AvailabilityCalculator.Calculate(buckets).UsableCents));
    }

    [Theory]
    [InlineData(7147, 2021, 2, 1, "56")]
    [InlineData(6887, 2020, 1, 1, "49.5")]
    [InlineData(6824, 2020, 8, 12, "51.08")]
    [InlineData(6760, 2025, 1, 17, "8.09")]
    public void La_misma_politica_mantiene_periodos_y_disponible_para_angel_erick_luis_y_maribel(
        int employeeId,
        int year,
        int month,
        int day,
        string expectedAvailable)
    {
        var rows = employeeId switch
        {
            7147 => AngelRows(),
            6887 => ErickRows(),
            6824 => LuisRows(),
            6760 => MaribelRows(),
            _ => []
        };

        var projection = VacationOpeningLedgerProjection.Map(
            WithReservations(rows),
            new Dictionary<int, DateOnly?> { [employeeId] = new DateOnly(year, month, day) },
            new Dictionary<int, decimal>(),
            AsOf);
        var buckets = VacationPlanningDataSource.Classify(ToLedgerRows(projection), ExpiredDaysPolicy.Carry);
        buckets = VacationPlanningDataSource.ApplyOpeningAdjustments(buckets, projection, suspenseDays: 0m);

        Assert.Equal(
            decimal.Parse(expectedAvailable, System.Globalization.CultureInfo.InvariantCulture),
            PlanningCents.ToDays(AvailabilityCalculator.Calculate(buckets).UsableCents));
    }

    [Fact]
    public void El_suspense_del_vinculo_reduce_disponible_sin_crear_periodo_operativo()
    {
        var projection = VacationOpeningLedgerProjection.Map(
            JenniRows(),
            new Dictionary<int, DateOnly?> { [6761] = new DateOnly(2019, 2, 4) },
            new Dictionary<int, decimal> { [6761] = 15m },
            AsOf);

        var suspense = projection.Single(row => string.IsNullOrEmpty(row.Period));
        Assert.Equal(-15m, suspense.PendingBalance);
        Assert.Equal(VacationLedgerCategory.Legales, suspense.BagType);

        var buckets = VacationPlanningDataSource.Classify(ToLedgerRows(projection), ExpiredDaysPolicy.Carry);
        buckets = VacationPlanningDataSource.ApplyOpeningAdjustments(buckets, projection, suspenseDays: 15m);
        Assert.Equal(40.75m, PlanningCents.ToDays(AvailabilityCalculator.Calculate(buckets).UsableCents));
    }


    [Fact]
    public void Las_reservas_se_descuentan_una_sola_vez_en_la_proyeccion()
    {
        var rows = new[]
        {
            new OpeningTempLedgerRow(
                TempLedgerId: 1,
                EmployeeId: 9003,
                Period: "2025-2026",
                Ganadas: 30m,
                Tomadas: 0m,
                Compensadas: 0m,
                Truncas: 0m,
                SaldoPendiente: 30m,
                ReservasAprobadas: 2m,
                Confianza: "Alta"),
        };

        var projection = VacationOpeningLedgerProjection.Map(
            rows,
            new Dictionary<int, DateOnly?> { [9003] = new DateOnly(2020, 1, 1) },
            new Dictionary<int, decimal>(),
            AsOf);
        var period = projection.Single();
        Assert.Equal(28m, period.PendingBalance);

        var buckets = VacationPlanningDataSource.Classify(ToLedgerRows(projection), ExpiredDaysPolicy.Carry);
        Assert.Equal(28m, PlanningCents.ToDays(buckets.LegalCurrentCents));
        Assert.Equal(28m, PlanningCents.ToDays(AvailabilityCalculator.Calculate(buckets).UsableCents));
    }

    [Fact]
    public void La_proyeccion_lee_ac_vn_persistido_desde_temp()
    {
        var rows = new[]
        {
            new OpeningTempLedgerRow(
                TempLedgerId: 1,
                EmployeeId: 6761,
                Period: "2024-2025",
                Ganadas: 30m,
                Tomadas: 29m,
                Compensadas: 0m,
                Truncas: 0m,
                SaldoPendiente: 1m,
                ReservasAprobadas: 0m,
                Confianza: "Alta",
                LedgerType: VacationLedgerCategory.LegalesVencidas,
                Acumuladas: 1m),
        };

        var projection = VacationOpeningLedgerProjection.Map(
            rows,
            new Dictionary<int, DateOnly?> { [6761] = new DateOnly(2019, 2, 4) },
            new Dictionary<int, decimal>(),
            AsOf);
        var row = projection.Single();

        Assert.Equal(VacationLedgerCategory.LegalesVencidas, row.BagType);
        Assert.Equal(1m, row.AccumulatedDays);
        Assert.Equal(1m, row.PendingBalance);

        var buckets = VacationPlanningDataSource.Classify(ToLedgerRows(projection), ExpiredDaysPolicy.Carry);
        Assert.Equal(0m, PlanningCents.ToDays(buckets.LegalExpiredCents));
        Assert.Equal(1m, PlanningCents.ToDays(buckets.AcumuladasExpiredCents));
        Assert.Equal(1m, PlanningCents.ToDays(AvailabilityCalculator.Calculate(buckets).UsableCents));
    }
    private static IReadOnlyList<LedgerBalanceRow> ToLedgerRows(IEnumerable<VacationLedgerFinal> rows) =>
        rows.Select(row => new LedgerBalanceRow(
            row.BagType,
            row.PendingBalance,
            row.TruncatedDays,
            row.AccumulatedDays)).ToList();

    private static IReadOnlyList<OpeningTempLedgerRow> WithReservations(IReadOnlyList<OpeningTempLedgerRow> rows) => rows;

    private static IReadOnlyList<OpeningTempLedgerRow> JenniRows() =>
    [
        Row(6761, "2019-2020", 30, 30, 0, 0, 0),
        Row(6761, "2020-2021", 30, 30, 0, 0, 0),
        Row(6761, "2021-2022", 30, 30, 0, 0, 0),
        Row(6761, "2022-2023", 30, 30, 0, 0, 0),
        Row(6761, "2023-2024", 30, 30, 0, 0, 0),
        Row(6761, "2024-2025", 30, 26, 0, 0, 4),
        Row(6761, "2025-2026", 30, 0, 0, 0, 30),
        Row(6761, "2026-2027", 0, 3, 0, 24.75m, 21.75m),
    ];

    private static IReadOnlyList<OpeningTempLedgerRow> AngelRows() =>
    [
        Row(7147, "2021-2022", 30, 30, 0, 0, 0),
        Row(7147, "2022-2023", 30, 23, 7, 0, 0),
        Row(7147, "2023-2024", 30, 30, 0, 0, 0),
        Row(7147, "2024-2025", 30, 22, 0, 0, 8),
        Row(7147, "2025-2026", 30, 0, 0, 0, 30),
        Row(7147, "2026-2027", 0, 7, 0, 25m, 18m),
    ];

    private static IReadOnlyList<OpeningTempLedgerRow> ErickRows() =>
    [
        Row(6887, "2025-2026", 30, 0, 0, 0, 30),
        Row(6887, "2026-2027", 0, 8, 0, 27.50m, 19.50m),
    ];

    private static IReadOnlyList<OpeningTempLedgerRow> LuisRows() =>
    [
        Row(6824, "2024-2025", 30, 7, 0, 0, 23),
        Row(6824, "2025-2026", 30, 0, 0, 0, 30),
        Row(6824, "2026-2027", 0, 11, 0, 9.08m, -1.92m),
    ];

    private static IReadOnlyList<OpeningTempLedgerRow> MaribelRows() =>
    [
        Row(6760, "2025-2026", 30, 30, 0, 0, 0),
        Row(6760, "2026-2027", 0, 18, 0, 26.09m, 8.09m),
    ];

    private static OpeningTempLedgerRow Row(
        int employeeId,
        string period,
        decimal ganadas,
        decimal tomadas,
        decimal compensadas,
        decimal truncas,
        decimal saldo) =>
        new(
            TempLedgerId: employeeId * 100 + period.GetHashCode(StringComparison.Ordinal) % 100,
            EmployeeId: employeeId,
            Period: period,
            Ganadas: ganadas,
            Tomadas: tomadas,
            Compensadas: compensadas,
            Truncas: truncas,
            SaldoPendiente: saldo,
            ReservasAprobadas: 0m,
            Confianza: "Alta");
}
