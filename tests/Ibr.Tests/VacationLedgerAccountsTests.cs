using Ibr.Application.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

public sealed class VacationLedgerAccountsTests
{
    private const int EmployeeId = 42;
    private const string Vinculo = "BUK:42:2024-01-01";
    private const string Period = "2026-2027";

    [Fact]
    public void Separa_saldo_reserva_disponible_y_suspense()
    {
        var summary = VacationLedgerAccounts.Build(
            [
                Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 30m),
                Entry(2, VacationMovementType.Goce, VacationMovementBag.Legales, -10m),
                Entry(3, VacationMovementType.Compensacion, VacationMovementBag.Legales, -3m, period: null),
            ],
            reservations:
            [
                Reservation(100, D(2026, 8, 1)),
                Reservation(100, D(2026, 8, 2)),
                Reservation(101, D(2026, 9, 1), period: null),
            ]);

        var row = Assert.Single(summary.Rows, item => item.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(30m, row.DerechosGenerados);
        Assert.Equal(10m, row.GoceEfectivo);
        Assert.Equal(20m, row.SaldoPendiente);
        Assert.Equal(2m, row.ReservasAprobadas);
        Assert.Equal(18m, row.SaldoDisponible);

        Assert.Equal(3m, summary.TotalSuspense);
        Assert.Equal(3m, summary.TotalReservas);
        Assert.Equal(20m, summary.TotalSaldoPendiente);
        Assert.Equal(14m, summary.TotalDisponible);
        Assert.Single(summary.SuspenseRows);
    }

    [Fact]
    public void El_mismo_dia_reserva_una_sola_vez_y_conserva_los_dos_ids()
    {
        var summary = VacationLedgerAccounts.Build(
            [Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m)],
            reservations:
            [
                Reservation(200, D(2026, 8, 1)),
                Reservation(201, D(2026, 8, 1)),
                Reservation(200, D(2026, 8, 2)),
            ]);

        Assert.Equal(2m, summary.TotalReservas);
        Assert.Equal(8m, summary.TotalDisponible);

        var conflict = Assert.Single(summary.Conflicts);
        Assert.Equal(new DateOnly(2026, 8, 1), conflict.Date);
        Assert.Equal([200, 201], conflict.VacationIds);
    }

    [Fact]
    public void Una_compensacion_periodizada_no_va_a_suspense()
    {
        var summary = VacationLedgerAccounts.Build(
        [
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 30m),
            Entry(2, VacationMovementType.Compensacion, VacationMovementBag.Legales, -4m),
        ]);

        var row = Assert.Single(summary.Rows);
        Assert.Equal(4m, row.Compensaciones);
        Assert.Equal(26m, row.SaldoPendiente);
        Assert.Equal(0m, summary.TotalSuspense);
        Assert.Empty(summary.SuspenseRows);
    }

    [Fact]
    public void Un_reverso_valido_deja_neto_cero_sin_doble_devolucion()
    {
        var entries = new[]
        {
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 30m),
            Entry(2, VacationMovementType.Goce, VacationMovementBag.Legales, -10m),
            Entry(3, VacationMovementType.Goce, VacationMovementBag.Legales, 10m, reversalOf: 2),
        };

        Assert.Empty(VacationLedgerReversals.Validate(entries));

        var summary = VacationLedgerAccounts.Build(entries);
        var row = Assert.Single(summary.Rows);
        Assert.Equal(30m, row.SaldoPendiente);
        Assert.Equal(0m, row.GoceEfectivo);
    }

    [Fact]
    public void Un_original_excluido_con_contrapartida_es_rechazado()
    {
        var entries = new[]
        {
            Entry(1, VacationMovementType.Goce, VacationMovementBag.Legales, -10m, state: VacationMovementState.Anulado),
            Entry(2, VacationMovementType.Goce, VacationMovementBag.Legales, 10m, reversalOf: 1),
        };

        var errors = VacationLedgerReversals.Validate(entries);
        Assert.Contains(errors, error => error.Contains("excluido"));
        Assert.Throws<InvalidOperationException>(() => VacationLedgerAccounts.Build(entries));
    }

    [Fact]
    public void Una_segunda_contrapartida_es_rechazada()
    {
        var entries = new[]
        {
            Entry(1, VacationMovementType.Goce, VacationMovementBag.Legales, -10m),
            Entry(2, VacationMovementType.Goce, VacationMovementBag.Legales, 10m, reversalOf: 1),
            Entry(3, VacationMovementType.Goce, VacationMovementBag.Legales, 10m, reversalOf: 1),
        };

        var errors = VacationLedgerReversals.Validate(entries);
        Assert.Contains(errors, error => error.Contains("más de una contrapartida"));
        Assert.Throws<InvalidOperationException>(() => VacationLedgerAccounts.Build(entries));
    }

    [Fact]
    public void El_convenio_AC_VN_rescata_solo_lo_no_consumido_y_deja_neto_cero()
    {
        var plan = VacationConventionPlanner.Plan(new VacationConvention(
            EmployeeId,
            Vinculo,
            Period,
            DocumentedDays: 4m,
            AvailableNonConsumedDays: 6m,
            ExpirationDate: D(2026, 12, 31)));

        Assert.Equal(4m, plan.RescuedDays);
        Assert.Equal(0m, plan.Legs.Sum(leg => leg.Days));
        Assert.Contains(plan.Legs, leg => leg.Bag == VacationMovementBag.Legales && leg.Days == -4m);
        Assert.Contains(plan.Legs, leg => leg.Bag == VacationMovementBag.LegalesVencidasAcumuladas && leg.Days == 4m);
    }

    [Fact]
    public void El_convenio_se_limita_a_los_dias_no_consumidos()
    {
        var plan = VacationConventionPlanner.Plan(new VacationConvention(
            EmployeeId,
            Vinculo,
            Period,
            DocumentedDays: 9m,
            AvailableNonConsumedDays: 2m,
            ExpirationDate: D(2026, 12, 31)));

        Assert.Equal(2m, plan.RescuedDays);
        Assert.Equal(0m, plan.Legs.Sum(leg => leg.Days));
    }

    private static VacationLedgerEntry Entry(
        int id,
        string type,
        string? bag,
        decimal days,
        string? period = Period,
        string? vinculo = Vinculo,
        string state = VacationMovementState.Vigente,
        int? reversalOf = null,
        decimal? devengo = null)
    {
        if (devengo is not null)
        {
            return new VacationLedgerEntry(
                id,
                EmployeeId,
                VacationMovementType.Devengo,
                VacationMovementBag.Legales,
                period,
                D(2026, 1, 1),
                devengo.Value,
                state,
                VinculoLaboralId: vinculo);
        }

        return new VacationLedgerEntry(
            id,
            EmployeeId,
            type,
            bag,
            period,
            D(2026, 6, 1),
            days,
            state,
            VinculoLaboralId: vinculo,
            ReversalOfMovementId: reversalOf);
    }

    private static VacationReservationDay Reservation(
        int vacationId,
        DateOnly date,
        string? period = Period,
        string? bag = VacationMovementBag.Legales) =>
        new(vacationId, date, 1m, Vinculo, period, bag);

    private static DateOnly D(int year, int month, int day) => new(year, month, day);
}
