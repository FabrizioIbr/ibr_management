using Ibr.Application.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

public sealed class VacationLedgerAccountsTests
{
    private const int EmployeeId = 42;
    private const string Vinculo = "BUK:42:2024-01-01";
    private const string Period = "2026-2027";

    [Fact]
    public void Separa_saldo_total_reservas_y_disponible_sin_descontar_reservas_dos_veces()
    {
        var summary = VacationLedgerAccounts.Build(
        [
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 21m),
            Entry(2, VacationMovementType.Truncas, VacationMovementBag.Truncas, 28.75m),
        ],
        reservations:
        [
            Reservation(901, D(2026, 12, 17), days: 1m),
        ]);

        Assert.Equal(49.75m, summary.Rows.Sum(row => row.SaldoPendiente));
        Assert.Equal(1m, summary.TotalReservas);
        Assert.Equal(48.75m, summary.TotalDisponible);
        Assert.Equal(1m, summary.Rows.Sum(row => row.ReservasAprobadas));
        Assert.Equal(48.75m, summary.Rows.Sum(row => row.SaldoDisponible));
    }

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
        // La reserva sin período pero con bolsa se imputa por FIFO a la única fila compatible.
        Assert.Equal(3m, row.ReservasAprobadas);
        Assert.Equal(17m, row.SaldoDisponible);

        Assert.Equal(3m, summary.TotalSuspense);
        Assert.Equal(3m, summary.TotalReservas);
        Assert.Equal(20m, summary.TotalSaldoPendiente);
        Assert.Equal(14m, summary.TotalDisponible);
        Assert.Equal(0m, summary.ReservasSinAsignar);
        Assert.Single(summary.SuspenseRows);
    }

    [Fact]
    public void Conserva_saldo_negativo_pero_bloquea_disponibilidad_y_reserva()
    {
        var summary = VacationLedgerAccounts.Build(
            [Entry(1, VacationMovementType.Goce, VacationMovementBag.Legales, -3.92m)],
            reservations: [Reservation(100, D(2026, 8, 1))]);

        var row = Assert.Single(summary.Rows, item => item.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(-3.92m, row.SaldoPendiente);
        Assert.Equal(0m, row.SaldoDisponible);
        Assert.Equal(0m, row.ReservasAprobadas);
        Assert.Equal(-3.92m, summary.TotalSaldoPendiente);
        // La reserva no se imputa contra el déficit; queda como retención sin asignar.
        Assert.Equal(-1m, summary.TotalDisponible);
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

    [Fact]
    public void Una_reserva_sin_periodo_pero_con_bolsa_se_asigna_por_fifo_entre_periodos()
    {
        var summary = VacationLedgerAccounts.Build(
        [
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 5m, period: "2025-2026"),
            Entry(2, VacationMovementType.Devengo, VacationMovementBag.Legales, 5m, period: "2026-2027"),
        ],
        reservations:
        [
            Reservation(300, D(2026, 8, 1), period: null, bag: VacationMovementBag.Legales, days: 7m),
        ]);

        var oldest = Assert.Single(summary.Rows, row => row.Period == "2025-2026");
        Assert.Equal(5m, oldest.ReservasAprobadas);
        Assert.Equal(0m, oldest.SaldoDisponible);

        var newest = Assert.Single(summary.Rows, row => row.Period == "2026-2027");
        Assert.Equal(2m, newest.ReservasAprobadas);
        Assert.Equal(3m, newest.SaldoDisponible);

        Assert.Equal(7m, summary.TotalReservas);
        Assert.Equal(0m, summary.ReservasSinAsignar);
        Assert.Equal(3m, summary.TotalDisponible);
    }

    [Fact]
    public void Una_reserva_sin_periodo_ni_bolsa_restringe_el_global_sin_tocar_la_fila()
    {
        var summary = VacationLedgerAccounts.Build(
            [Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m)],
            reservations:
            [
                Reservation(310, D(2026, 8, 1), period: null, bag: null, days: 1m),
            ]);

        var row = Assert.Single(summary.Rows);
        Assert.Equal(0m, row.ReservasAprobadas);
        Assert.Equal(10m, row.SaldoDisponible);
        Assert.Equal(1m, summary.ReservasSinAsignar);
        Assert.Equal(9m, summary.TotalDisponible);
        Assert.False(summary.PuedeConsumir(10m));
        Assert.True(summary.PuedeConsumir(9m));
    }

    [Fact]
    public void El_suspense_restringe_el_disponible_operativo_sin_fifo()
    {
        var summary = VacationLedgerAccounts.Build(
        [
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m),
            Entry(2, VacationMovementType.Compensacion, VacationMovementBag.Legales, -4m, period: null),
        ]);

        var row = Assert.Single(summary.Rows, item => item.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(10m, row.SaldoDisponible);

        Assert.Equal(4m, summary.TotalSuspense);
        Assert.Equal(6m, summary.TotalDisponible);
        Assert.False(summary.PuedeConsumir(7m));
        Assert.True(summary.PuedeConsumir(6m));
    }

    [Fact]
    public void Movimientos_sin_vinculo_quedan_aislados_por_empleado_y_no_son_operativos()
    {
        var summary = VacationLedgerAccounts.Build(
        [
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m, vinculo: null, employeeId: 1),
            Entry(2, VacationMovementType.Devengo, VacationMovementBag.Legales, 5m, vinculo: null, employeeId: 2),
        ]);

        Assert.Equal(2, summary.Rows.Count);
        Assert.All(summary.Rows, row => Assert.False(row.EsOperativa));
        Assert.Equal([1, 2], summary.Rows.Select(row => row.EmployeeId));
        Assert.Equal(15m, summary.TotalSaldoPendiente);
        Assert.Equal(15m, summary.TotalNoOperativo);
        Assert.Equal(0m, summary.TotalDisponible);
    }

    [Fact]
    public void Un_reverso_con_magnitud_distinta_es_rechazado()
    {
        var entries = new[]
        {
            Entry(1, VacationMovementType.Goce, VacationMovementBag.Legales, -10m),
            Entry(2, VacationMovementType.Goce, VacationMovementBag.Legales, 9m, reversalOf: 1),
        };

        var errors = VacationLedgerReversals.Validate(entries);
        Assert.Contains(errors, error => error.Contains("magnitud"));
        Assert.Throws<InvalidOperationException>(() => VacationLedgerAccounts.Build(entries));
    }

    [Fact]
    public void Un_reverso_con_vinculo_distinto_es_rechazado()
    {
        var entries = new[]
        {
            Entry(1, VacationMovementType.Goce, VacationMovementBag.Legales, -10m,
                earningPeriodId: "2024", period: "2025-2026"),
            Entry(2, VacationMovementType.Goce, VacationMovementBag.LegalesVencidas, 10m, reversalOf: 1,
                vinculo: "BUK:42:2020-01-01", earningPeriodId: "2025", period: "2026-2027"),
        };

        var errors = VacationLedgerReversals.Validate(entries);
        Assert.Contains(errors, error => error.Contains("vínculo"));
        Assert.Throws<InvalidOperationException>(() => VacationLedgerAccounts.Build(entries));
    }

    [Fact]
    public void Un_reverso_con_periodo_de_devengo_distinto_es_rechazado()
    {
        var entries = new[]
        {
            Entry(1, VacationMovementType.Goce, VacationMovementBag.Legales, -10m, earningPeriodId: "2024"),
            Entry(2, VacationMovementType.Goce, VacationMovementBag.Legales, 10m, reversalOf: 1, earningPeriodId: "2025"),
        };

        var errors = VacationLedgerReversals.Validate(entries);
        Assert.Contains(errors, error => error.Contains("período de devengo"));
    }

    [Fact]
    public void Un_reverso_con_periodo_de_imputacion_distinto_es_rechazado()
    {
        var entries = new[]
        {
            Entry(1, VacationMovementType.Goce, VacationMovementBag.Legales, -10m, period: "2025-2026"),
            Entry(2, VacationMovementType.Goce, VacationMovementBag.Legales, 10m, reversalOf: 1, period: "2026-2027"),
        };

        var errors = VacationLedgerReversals.Validate(entries);
        Assert.Contains(errors, error => error.Contains("período de imputación"));
    }

    [Fact]
    public void Un_reverso_con_bolsa_distinta_es_rechazado()
    {
        var entries = new[]
        {
            Entry(1, VacationMovementType.Goce, VacationMovementBag.Legales, -10m),
            Entry(2, VacationMovementType.Goce, VacationMovementBag.LegalesVencidas, 10m, reversalOf: 1),
        };

        var errors = VacationLedgerReversals.Validate(entries);
        Assert.Contains(errors, error => error.Contains("bolsa"));
    }

    [Fact]
    public void No_usa_el_saldo_de_otro_empleado_para_cubrir_una_retencion()
    {
        const string vinculo1 = "BUK:1:2024-01-01";
        const string vinculo2 = "BUK:2:2024-01-01";

        var summary = VacationLedgerAccounts.Build(
        [
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m, vinculo: vinculo1, employeeId: 1),
            Entry(2, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m, vinculo: vinculo2, employeeId: 2),
        ],
        reservations:
        [
            Reservation(400, D(2026, 8, 1), period: null, bag: null, days: 10m, vinculo: vinculo1, employeeId: 1),
        ]);

        Assert.Equal(10m, summary.TotalDisponible);

        var blocked = summary.PuedeConsumir(1, vinculo1, Period, 1m);
        Assert.False(blocked.Allowed);
        Assert.Equal(0m, blocked.DisponibleVinculo);
        Assert.Contains("vínculo", blocked.Motivo);

        var allowed = summary.PuedeConsumir(2, vinculo2, Period, 10m);
        Assert.True(allowed.Allowed);
        Assert.Equal(10m, allowed.DisponibleVinculo);
    }

    [Fact]
    public void No_usa_el_saldo_de_otro_vinculo_del_mismo_empleado_para_cubrir_una_retencion()
    {
        const string vinculo1 = "BUK:1:2024-01-01";
        const string vinculo2 = "BUK:1:2020-01-01";

        var summary = VacationLedgerAccounts.Build(
        [
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m, vinculo: vinculo1, employeeId: 1),
            Entry(2, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m, vinculo: vinculo2, employeeId: 1),
        ],
        reservations:
        [
            Reservation(410, D(2026, 8, 1), period: null, bag: null, days: 8m, vinculo: vinculo2, employeeId: 1),
        ]);

        Assert.False(summary.PuedeConsumir(1, vinculo2, Period, 3m).Allowed);
        Assert.True(summary.PuedeConsumir(1, vinculo2, Period, 2m).Allowed);
        Assert.True(summary.PuedeConsumir(1, vinculo1, Period, 10m).Allowed);
    }

    [Fact]
    public void El_suspense_restringe_solo_su_vinculo()
    {
        const string vinculo1 = "BUK:1:2024-01-01";
        const string vinculo2 = "BUK:1:2020-01-01";

        var summary = VacationLedgerAccounts.Build(
        [
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m, vinculo: vinculo1, employeeId: 1),
            Entry(2, VacationMovementType.Compensacion, VacationMovementBag.Legales, -4m, period: null,
                vinculo: vinculo1, employeeId: 1),
            Entry(3, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m, vinculo: vinculo2, employeeId: 1),
        ]);

        Assert.False(summary.PuedeConsumir(1, vinculo1, Period, 7m).Allowed);
        Assert.True(summary.PuedeConsumir(1, vinculo1, Period, 6m).Allowed);
        Assert.True(summary.PuedeConsumir(1, vinculo2, Period, 10m).Allowed);
    }

    [Fact]
    public void El_periodo_y_el_vinculo_se_validan_simultaneamente()
    {
        const string vinculo = "BUK:1:2024-01-01";

        var summary = VacationLedgerAccounts.Build(
        [
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 5m, period: "2025-2026",
                vinculo: vinculo, employeeId: 1),
            Entry(2, VacationMovementType.Devengo, VacationMovementBag.Legales, 5m, period: "2026-2027",
                vinculo: vinculo, employeeId: 1),
        ],
        reservations:
        [
            Reservation(420, D(2026, 8, 1), period: null, bag: null, days: 8m, vinculo: vinculo, employeeId: 1),
        ]);

        var firstPeriod = summary.PuedeConsumir(1, vinculo, "2025-2026", 5m);
        Assert.False(firstPeriod.Allowed);
        Assert.Equal(5m, firstPeriod.DisponiblePeriodo);
        Assert.Equal(2m, firstPeriod.DisponibleVinculo);

        Assert.True(summary.PuedeConsumir(1, vinculo, "2025-2026", 2m).Allowed);
        Assert.False(summary.PuedeConsumir(1, vinculo, "2026-2027", 3m).Allowed);
        Assert.True(summary.PuedeConsumir(1, vinculo, "2026-2027", 2m).Allowed);
    }

    [Fact]
    public void Una_cuenta_sin_vinculo_no_es_operativa_ni_presta_disponibilidad()
    {
        var summary = VacationLedgerAccounts.Build(
        [
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m, vinculo: null, employeeId: 1),
        ]);

        Assert.False(summary.PuedeConsumir(1, null, Period, 1m).Allowed);
        Assert.False(summary.PuedeConsumir(1, "BUK:1:2024-01-01", Period, 1m).Allowed);
        Assert.Contains("Sin cuenta operativa", summary.PuedeConsumir(1, "BUK:1:2024-01-01", Period, 1m).Motivo);
    }

    [Fact]
    public void Un_negativo_historico_ambiguo_no_incrementa_disponibilidad_y_queda_en_revision()
    {
        var summary = VacationLedgerAccounts.Build(
        [
            Entry(1, VacationMovementType.Ganadas, VacationMovementBag.Legales, 30m),
            Entry(2, VacationMovementType.Tomadas, VacationMovementBag.Legales, 10m),
            Entry(3, VacationMovementType.Tomadas, VacationMovementBag.Legales, -10m),
        ]);

        var row = Assert.Single(summary.Rows);
        Assert.Equal(10m, row.GoceEfectivo);
        Assert.Equal(20m, row.SaldoPendiente);
        Assert.Equal(20m, summary.TotalDisponible);

        var review = Assert.Single(summary.ReviewEntries);
        Assert.Equal(3, review.Id);
        Assert.Equal(-10m, review.Days);
    }

    [Fact]
    public void Un_reverso_de_un_negativo_ambiguo_requiere_revision()
    {
        var entries = new[]
        {
            Entry(1, VacationMovementType.Tomadas, VacationMovementBag.Legales, -10m),
            Entry(2, VacationMovementType.Tomadas, VacationMovementBag.Legales, 10m, reversalOf: 1),
        };

        var errors = VacationLedgerReversals.Validate(entries);
        Assert.Contains(errors, error => error.Contains("requiere revisión"));
        Assert.Throws<InvalidOperationException>(() => VacationLedgerAccounts.Build(entries));
    }

    [Fact]
    public void Un_vinculo_deficitario_no_bloquea_otro_con_saldo_suficiente()
    {
        const string vinculo1 = "BUK:1:2024-01-01";
        const string vinculo2 = "BUK:2:2024-01-01";

        var summary = VacationLedgerAccounts.Build(
        [
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m,
                vinculo: vinculo1, employeeId: 1),
            Entry(2, VacationMovementType.Devengo, VacationMovementBag.Legales, 10m,
                vinculo: vinculo2, employeeId: 2),
            Entry(3, VacationMovementType.Compensacion, VacationMovementBag.Legales, -20m, period: null,
                vinculo: vinculo2, employeeId: 2),
        ]);

        Assert.Equal(0m, summary.TotalDisponible);

        var allowed = summary.PuedeConsumir(1, vinculo1, Period, 10m);
        Assert.True(allowed.Allowed);
        Assert.Equal(10m, allowed.DisponiblePeriodo);
        Assert.Equal(10m, allowed.DisponibleVinculo);
        Assert.Equal(0m, allowed.DisponibleGlobal);

        var blocked = summary.PuedeConsumir(2, vinculo2, Period, 1m);
        Assert.False(blocked.Allowed);
        Assert.True(blocked.DisponibleVinculo < 0m);
    }

    [Fact]
    public void El_fifo_recibe_la_clasificacion_ac_vn_de_apertura_sin_perder_el_saldo()
    {
        var entries = new[]
        {
            new VacationLedgerEntry(1, EmployeeId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2024-2025", D(2026, 11, 30), 4m,
                VinculoLaboralId: Vinculo,
                SourceRecordKey: VacationOpeningComponent.Derechos,
                ReferenceType: VacationMovementReference.Apertura,
                ClassificationBag: VacationLedgerCategory.LegalesVencidas,
                AccumulatedEvidence: 1m),
            new VacationLedgerEntry(2, EmployeeId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2024-2025", D(2026, 11, 30), -3m,
                VinculoLaboralId: Vinculo,
                SourceRecordKey: VacationOpeningComponent.Goce,
                ReferenceType: VacationMovementReference.Apertura,
                ClassificationBag: VacationLedgerCategory.LegalesVencidas),
            new VacationLedgerEntry(3, EmployeeId, VacationMovementType.Devengo, VacationMovementBag.Legales,
                "2025-2026", D(2026, 11, 30), 10m, VinculoLaboralId: Vinculo),
        };

        var summary = VacationLedgerAccounts.Build(entries);
        var vencida = Assert.Single(summary.Rows, row => row.BagType == VacationLedgerCategory.LegalesVencidas);
        Assert.Equal(1m, vencida.SaldoPendiente);
        Assert.Equal(1m, vencida.DiasAcumulados);
        Assert.Equal(1m, summary.BagBalance.Acumulada);
        Assert.Equal(0m, summary.BagBalance.Vencida);
        Assert.Equal(10m, summary.BagBalance.Disponible);

        var fifo = VacationLedgerAccounts.AllocateFifo(summary.Rows, EmployeeId, Vinculo, 1m);
        var allocation = Assert.Single(fifo);
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, allocation.BagType);
        Assert.Equal(1m, allocation.Days);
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
        string? earningPeriodId = null,
        int employeeId = EmployeeId) =>
        new(
            id,
            employeeId,
            type,
            bag,
            period,
            D(2026, 6, 1),
            days,
            state,
            VinculoLaboralId: vinculo,
            EarningPeriodId: earningPeriodId,
            ReversalOfMovementId: reversalOf);

    private static VacationReservationDay Reservation(
        int vacationId,
        DateOnly date,
        string? period = Period,
        string? bag = VacationMovementBag.Legales,
        decimal days = 1m,
        string? vinculo = Vinculo,
        int employeeId = EmployeeId) =>
        new(vacationId, date, days, vinculo, period, bag, employeeId);

    private static DateOnly D(int year, int month, int day) => new(year, month, day);
}
