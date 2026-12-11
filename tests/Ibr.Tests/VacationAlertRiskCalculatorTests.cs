using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Alerts;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

public sealed class VacationAlertRiskCalculatorTests
{
    private static readonly DateOnly AsOf = new(2026, 11, 25);

    [Fact]
    public void Critico_y_alto_se_incluyen_y_lo_que_vence_despues_de_seis_meses_no()
    {
        var risk = Calculate(
            ledger:
            [
                Ledger(1, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 1, 15)),
                Ledger(2, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 4, 15)),
                Ledger(3, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 7, 1))
            ]);

        Assert.Equal(20m, risk.DiasRiesgo);
        Assert.Equal(10m, risk.DiasCriticos);
        Assert.Equal(10m, risk.DiasAltos);
        Assert.Equal(0m, risk.DiasVencidos);
        Assert.Equal(0m, risk.DiasAcumulados);
        Assert.Equal(2, risk.Periodos.Count);
    }

    [Fact]
    public void Vencidos_y_acumulados_protegidos_se_incluyen_como_obligaciones()
    {
        var risk = Calculate(
            ledger:
            [
                Ledger(1, VacationLedgerCategory.LegalesVencidas, 10m, null, accumulated: 4m),
                Ledger(2, VacationLedgerCategory.Legales, 5m, new DateOnly(2026, 10, 1))
            ]);

        Assert.Equal(15m, risk.DiasRiesgo);
        Assert.Equal(11m, risk.DiasVencidos);
        Assert.Equal(4m, risk.DiasAcumulados);
        Assert.Equal(VacationAlertRiskClass.Regularizacion, risk.Clasificacion);
    }

    [Fact]
    public void Truncas_no_son_necesidad_de_planificacion()
    {
        var risk = Calculate(
            ledger: [Ledger(1, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 1, 15), truncated: 3m)]);

        Assert.Equal(7m, risk.DiasRiesgo);
        Assert.Equal(7m, risk.DiasCriticos);
    }

    [Fact]
    public void Planes_eliminados_y_espejo_no_cubren()
    {
        var risk = Calculate(
            ledger: [Ledger(1, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 1, 15))],
            plans:
            [
                Plan(1, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10), deleted: true),
                Plan(2, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10), origin: VacationPlanOrigin.BukEspejo),
                Plan(3, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 6))
            ]);

        Assert.Equal(6m, risk.DiasPlanificadosValidos);
        Assert.Equal(6m, risk.CoberturaUnica);
        Assert.Equal(4m, risk.DiasPendientes);
    }

    [Fact]
    public void Solicitud_registrada_cubre_sin_estar_aprobada_y_la_aprobacion_se_informa_aparte()
    {
        var risk = Calculate(
            ledger: [Ledger(1, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 1, 15))],
            requests:
            [
                Request(100, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 6), "submitted"),
                Request(101, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 14), "approved")
            ]);

        Assert.Equal(10m, risk.DiasRegistradosBuk);
        Assert.Equal(5m, risk.DiasAprobadosBuk);
        Assert.Equal(10m, risk.CoberturaUnica);
        Assert.Equal(0m, risk.DiasPendientes);
    }

    [Fact]
    public void Plan_y_solicitud_del_mismo_rango_no_duplican_la_cobertura()
    {
        var risk = Calculate(
            ledger: [Ledger(1, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 1, 15))],
            plans: [Plan(1, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10))],
            requests: [Request(100, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10), "submitted")]);

        Assert.Equal(10m, risk.DiasPlanificadosValidos);
        Assert.Equal(10m, risk.DiasRegistradosBuk);
        Assert.Equal(10m, risk.CoberturaUnica);
        Assert.Equal(0m, risk.DiasPendientes);
    }

    [Fact]
    public void Plan_posterior_al_vencimiento_no_cubre_el_tramo()
    {
        var risk = Calculate(
            ledger: [Ledger(1, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 1, 15))],
            plans: [Plan(1, new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 10))]);

        Assert.Equal(0m, risk.DiasPlanificadosValidos);
        Assert.Equal(10m, risk.DiasPendientes);
    }

    [Fact]
    public void Planes_duplicados_no_duplican_la_planificacion()
    {
        var risk = Calculate(
            ledger: [Ledger(1, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 1, 15))],
            plans:
            [
                Plan(1, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5)),
                Plan(2, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5))
            ]);

        Assert.Equal(5m, risk.DiasPlanificadosValidos);
        Assert.Equal(5m, risk.CoberturaUnica);
    }

    [Fact]
    public void Ledger_bloqueado_no_presenta_riesgo_definitivo()
    {
        var risk = VacationAlertRiskCalculator.Calculate(
            1,
            [Ledger(1, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 1, 15))],
            [],
            [],
            AsOf,
            ExpiredDaysPolicy.Carry,
            ledgerBloqueado: true);

        Assert.True(risk.LedgerBloqueado);
        Assert.False(risk.TieneRiesgo);
        Assert.Equal(0m, risk.DiasRiesgo);
        Assert.Equal(VacationAlertRiskClass.Bloqueado, risk.Clasificacion);
    }

    [Fact]
    public void Cobertura_anterior_a_la_fecha_de_corte_no_cubre_riesgo_futuro()
    {
        var risk = Calculate(
            ledger: [Ledger(1, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 1, 15))],
            requests:
            [
                Request(100, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 10), "approved"),
                Request(101, new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 27), "approved")
            ]);

        Assert.Equal(3m, risk.DiasRegistradosBuk);
        Assert.Equal(3m, risk.DiasAprobadosBuk);
        Assert.Equal(3m, risk.CoberturaUnica);
        Assert.Equal(7m, risk.DiasPendientes);
    }

    private static VacationAlertEmployeeRisk Calculate(
        IReadOnlyList<VacationLedgerFinal> ledger,
        IReadOnlyList<VacationPlan>? plans = null,
        IReadOnlyList<VacationRequest>? requests = null) =>
        VacationAlertRiskCalculator.Calculate(
            1,
            ledger,
            plans ?? [],
            requests ?? [],
            AsOf,
            ExpiredDaysPolicy.Carry,
            ledgerBloqueado: false);

    private static VacationLedgerFinal Ledger(
        int ledgerId,
        string bagType,
        decimal pending,
        DateOnly? expires,
        decimal accumulated = 0m,
        decimal truncated = 0m) => new()
    {
        Id = ledgerId,
        EmployeeId = 1,
        Period = "2025-2026",
        BagType = bagType,
        PendingBalance = pending,
        MaxUseDate = expires,
        AccumulatedDays = accumulated,
        TruncatedDays = truncated,
        IsCurrent = true
    };

    private static VacationPlan Plan(
        int id,
        DateOnly start,
        DateOnly end,
        bool deleted = false,
        string origin = VacationPlanOrigin.Aprobador) => new()
    {
        Id = id,
        EmployeeId = 1,
        FechaInicioPropuesta = start,
        FechaFinPropuesta = end,
        DiasPropuestos = end.DayNumber - start.DayNumber + 1,
        Estado = VacationPlanStatus.Pendiente,
        Origen = origin,
        DeletedAt = deleted ? new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc) : null
    };

    private static VacationRequest Request(int id, DateOnly start, DateOnly end, string status) => new()
    {
        VacationId = id,
        EmployeeId = 1,
        StartDate = start,
        EndDate = end,
        CalendarDays = end.DayNumber - start.DayNumber + 1,
        WorkingDays = end.DayNumber - start.DayNumber + 1,
        Status = status,
        EstadoMapeo = VacationRequestMapeoEstado.Mapeada,
        RequiereAuditoria = false
    };
}
