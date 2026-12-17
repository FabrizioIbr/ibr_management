using Ibr.Application.Vacations.Indicators;

namespace Ibr.Tests;

/// <summary>
/// Casos exactos validados con el negocio (Bianco). El riesgo son solo los días con vencimiento
/// dentro del mes calendario evaluado, el remanente es riesgo − planificado y el gozado se separa
/// en riesgo/normal por fecha de vencimiento. Días calendario: sábados, domingos y feriados incluidos.
/// </summary>
public sealed class IndicatorFunnelTests
{
    private static readonly YearMonth Noviembre = new(2026, 11);
    private static readonly YearMonth Diciembre = new(2026, 12);
    private static readonly YearMonth Enero = new(2027, 1);

    /// <summary>Ventana de riesgo de las pruebas: seis meses desde el mes evaluado.</summary>
    private const int Horizonte = 180;

    private static FunnelInput Input(
        YearMonth reportMonth,
        DateOnly today,
        IReadOnlyList<FifoSlice> slices,
        IReadOnlyList<FunnelPlan>? plans = null,
        IReadOnlyList<FunnelRequest>? requests = null,
        IReadOnlyList<FunnelAllocation>? allocations = null,
        int horizonDays = Horizonte) =>
        new(reportMonth, today, slices, plans ?? [], requests ?? [], horizonDays, allocations);

    private static FunnelRequest Request(
        int id,
        DateOnly start,
        DateOnly end,
        string status = "approved",
        bool matchedExact = true,
        int? matchedPlanId = null,
        DateTime? registeredAt = null) =>
        new(id, start, end, status, registeredAt ?? new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), matchedExact, matchedPlanId);

    // =====================================================================
    // EJEMPLO 1 — Bianco en noviembre 2026
    //   Saldo 42.92 = 17 por vencer + 25.92 disponible
    //   Planificado 15 · Registrado 15 · Remanente 2 · Gozado 7
    // =====================================================================
    [Fact]
    public void Bianco_noviembre_2026()
    {
        var plan = new FunnelPlan(9, new DateOnly(2026, 11, 16), new DateOnly(2026, 11, 30), new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));

        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 9),
            [
                new FifoSlice(17, new DateOnly(2026, 11, 30)),   // por vencer este mes
                new FifoSlice(25.92m, null)                      // disponible (no vence)
            ],
            plans: [plan],
            requests:
            [
                // 31776: gozada en el mes sin plan local (se registró directo en Buk) → no es conciliación exacta.
                Request(1, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 8), matchedExact: false),
                Request(2, new DateOnly(2026, 11, 16), new DateOnly(2026, 11, 30), "approved", matchedPlanId: 9) // registrado 15
            ]));

        Assert.Equal(17m, entry.Necesario);      // solo lo que vence en noviembre
        Assert.Equal(15m, entry.Planificado);
        Assert.Equal(15m, entry.Registrado);
        Assert.Equal(2m, entry.Remanente);       // 17 − 15
        Assert.Equal(7m, entry.Ejecutado);       // gozado en riesgo
        Assert.Equal(7m, entry.EjecutadoTotal);
        Assert.Equal(0m, entry.EjecutadoNormal);
        Assert.Equal(25.92m, entry.SinVencimiento);
    }

    // =====================================================================
    // EJEMPLO 2 — Bianco en enero 2027
    //   Saldo 32 = 2 por vencer (18/01/2027) + 30 disponible
    //   Planificado 5 (2 + 3) · Registrado 5 · Gozado riesgo 2 · Gozado normal 3
    // =====================================================================
    [Fact]
    public void Ejecutado_usa_la_trazabilidad_del_motor_fifo()
    {
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 12, 31),
            [new FifoSlice(17, new DateOnly(2026, 11, 30))],
            allocations:
            [
                // La solicitud se partió: 3 días al periodo con vencimiento y 2 al que no vence.
                new FunnelAllocation(1, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 4), new DateOnly(2026, 11, 30), 3),
                new FunnelAllocation(1, new DateOnly(2026, 11, 5), new DateOnly(2026, 11, 6), null, 2),
                // Diciembre no pertenece al reporte de noviembre: no debe sumar.
                new FunnelAllocation(2, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 12), new DateOnly(2026, 11, 30), 3)
            ]));

        Assert.Equal(3m, entry.Ejecutado);
        Assert.Equal(5m, entry.EjecutadoTotal);
        Assert.Equal(2m, entry.EjecutadoNormal);
    }

    [Fact]
    public void Ejecutado_v2_usa_fecha_contable_y_no_reincorpora_reservas_sin_movimiento()
    {
        var effectiveGoce = new FunnelAllocation(
            34350, new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 2),
            new DateOnly(2026, 12, 31), 1m, LedgerId: 1, BagType: "Legales",
            EffectiveMovementDate: new DateOnly(2026, 12, 2), AlwaysRisk: false,
            Period: "2025-2026", VinculoLaboralId: "link", EarningPeriodId: "2025-2026");

        var entry = IndicatorFunnelCalculator.Compute(new FunnelInput(
            new YearMonth(2026, 12), new DateOnly(2026, 12, 17),
            [new FifoSlice(21m, new DateOnly(2026, 12, 31), Period: "2025-2026", BagType: "Legales", LedgerId: 1)],
            [], [Request(37584, new DateOnly(2026, 12, 17), new DateOnly(2026, 12, 17), "approved")],
            HorizonMonths: 3, Allocations: [effectiveGoce]));

        Assert.Equal(1m, entry.Ejecutado);
        Assert.Equal(1m, entry.Registrado);
    }

    [Fact]
    public void Ciclo_v2_mantiene_categorias_mutuamente_excluyentes_en_el_escenario_de_23_dias()
    {
        var start = new DateOnly(2027, 1, 1);
        var firstBooking = new DateOnly(2027, 1, 1);
        var entry = IndicatorFunnelCalculator.Compute(new FunnelInput(
            new YearMonth(2027, 1), new DateOnly(2027, 1, 31),
            [new FifoSlice(23m, new DateOnly(2027, 1, 31), Period: "2025-2026", BagType: "Legales", LedgerId: 77)],
            [
                new FunnelPlan(10, new DateOnly(2027, 1, 12), new DateOnly(2027, 1, 14), DateTime.UtcNow),
                new FunnelPlan(11, new DateOnly(2027, 1, 15), new DateOnly(2027, 1, 15), DateTime.UtcNow)
            ],
            [
                Request(1, firstBooking, new DateOnly(2027, 1, 4), "approved"),
                Request(2, new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 11), "approved"),
                Request(3, new DateOnly(2027, 1, 12), new DateOnly(2027, 1, 14), "submitted", matchedExact: false, matchedPlanId: 10)
            ],
            HorizonMonths: 3,
            Allocations: Enumerable.Range(1, 4).Select(day => new FunnelAllocation(
                1, new DateOnly(2027, 1, day), new DateOnly(2027, 1, day), new DateOnly(2027, 1, 31),
                1m, LedgerId: 77, BagType: "Legales", EffectiveMovementDate: new DateOnly(2027, 1, day),
                Period: "2025-2026", VinculoLaboralId: "link", EarningPeriodId: "2025-2026")).ToList()));

        Assert.Equal(23m, entry.Necesario);
        Assert.Equal(15m, entry.CoberturaRiesgo);
        Assert.Equal(8m, entry.Remanente);
        Assert.Equal(11m, entry.RegistradoTotal);
        Assert.Equal(4m, entry.EjecutadoTotal);
        Assert.Equal(12m, entry.Necesario - entry.RegistradoTotal);
        Assert.Equal(19m, entry.Necesario - entry.EjecutadoTotal);
    }

    [Fact]
    public void Bianco_enero_2027()
    {
        var planA = new FunnelPlan(11, new DateOnly(2027, 1, 13), new DateOnly(2027, 1, 14), new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        var planB = new FunnelPlan(12, new DateOnly(2027, 1, 25), new DateOnly(2027, 1, 27), new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));

        var entry = IndicatorFunnelCalculator.Compute(Input(
            Enero,
            new DateOnly(2027, 1, 31),
            [
                new FifoSlice(2, new DateOnly(2027, 1, 18)),     // por vencer
                new FifoSlice(30, null)                          // disponible
            ],
            plans: [planA, planB],
            requests:
            [
                Request(1, new DateOnly(2027, 1, 13), new DateOnly(2027, 1, 14), matchedPlanId: 11),
                Request(2, new DateOnly(2027, 1, 25), new DateOnly(2027, 1, 27), matchedPlanId: 12)
            ]));

        Assert.Equal(2m, entry.Necesario);
        Assert.Equal(2m, entry.Planificado);       // solo la porción que cubre riesgo
        Assert.Equal(5m, entry.PlanificadoTotal);  // 2 de riesgo + 3 normales
        Assert.Equal(2m, entry.Registrado);        // mismo reparto FIFO en la solicitud
        Assert.Equal(5m, entry.RegistradoTotal);
        Assert.Equal(0m, entry.Remanente);       // 2 − 5, nunca negativo
        Assert.Equal(2m, entry.Ejecutado);       // 13–14 caen antes del 18/01
        Assert.Equal(3m, entry.EjecutadoNormal); // 25–27 caen después del vencimiento
        Assert.Equal(5m, entry.EjecutadoTotal);
    }

    [Fact]
    public void Horizonte_trimestral_incluye_vencimientos_y_planes_de_los_tres_meses_calendario()
    {
        var entry = IndicatorFunnelCalculator.Compute(new FunnelInput(
            Enero,
            new DateOnly(2026, 12, 15),
            [
                new FifoSlice(10m, new DateOnly(2027, 1, 31)),
                new FifoSlice(20m, new DateOnly(2027, 3, 31)),
                new FifoSlice(50m, new DateOnly(2027, 4, 1)),
                new FifoSlice(12m, null, AlwaysRisk: true, IgnoreExpirationCutoff: true)
            ],
            [
                new FunnelPlan(1, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 5), new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc)),
                new FunnelPlan(2, new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 3), new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc))
            ],
            [],
            HorizonMonths: 3));

        Assert.Equal(30m, entry.Necesario);
        Assert.Equal(5m, entry.Planificado);
        Assert.Equal(25m, entry.Remanente);
    }

    [Fact]
    public void Indicador_nuevo_cuenta_solicitud_aprobada_sin_plan_y_excluye_pendiente()
    {
        var start = new DateOnly(2027, 2, 1);
        var entry = IndicatorFunnelCalculator.Compute(new FunnelInput(
            Enero,
            new DateOnly(2026, 12, 15),
            [new FifoSlice(10m, new DateOnly(2027, 3, 31))],
            [],
            [
                Request(1, start, start.AddDays(4), "approved", matchedExact: false),
                Request(2, new DateOnly(2027, 2, 10), new DateOnly(2027, 2, 14), "submitted", matchedExact: false)
            ],
            HorizonMonths: 3,
            RequireExactBukMatch: false));

        Assert.Equal(5m, entry.Registrado);
        Assert.Equal(5m, entry.CoberturaRiesgo);
        Assert.Equal(5m, entry.RegistradoSinPlan);
    }

    [Fact]
    public void Horizonte_de_febrero_usa_tres_meses_calendario_y_separa_deuda_vencida()
    {
        var february = new YearMonth(2027, 2);
        var entry = IndicatorFunnelCalculator.Compute(new FunnelInput(
            february,
            new DateOnly(2027, 1, 15),
            [
                new FifoSlice(2m, new DateOnly(2027, 1, 31), AlwaysRisk: true, IgnoreExpirationCutoff: true),
                new FifoSlice(1m, new DateOnly(2027, 2, 28)),
                new FifoSlice(4m, new DateOnly(2027, 4, 30)),
                new FifoSlice(5m, new DateOnly(2027, 5, 1))
            ],
            [],
            [],
            HorizonMonths: 3));

        Assert.Equal(5m, entry.Necesario);
        Assert.Equal(0m, entry.NecesarioVencido);
        Assert.Equal(5m, entry.NecesarioPorVencer);
        Assert.Equal(2m, entry.NecesarioTransicion);
    }

    [Fact]
    public void Fifo_conserva_precision_decimal_en_coberturas()
    {
        var allocation = FifoPool.Create([new FifoSlice(0.5m, null)])
            .Allocate(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 1));

        Assert.Equal(0.5m, allocation.WithoutExpiration);
        Assert.Equal(0.5m, allocation.NotCovered);
    }

    [Fact]
    public void Cobertura_separa_recuperacion_vencida_de_prevencion_y_no_duplica_fifo()
    {
        var entry = IndicatorFunnelCalculator.Compute(new FunnelInput(
            Enero,
            new DateOnly(2026, 12, 15),
            [
                new FifoSlice(5m, new DateOnly(2026, 12, 31), AlwaysRisk: true, IgnoreExpirationCutoff: true),
                new FifoSlice(5m, new DateOnly(2027, 3, 31))
            ],
            [
                new FunnelPlan(1, new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 5), new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)),
                new FunnelPlan(2, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 5), new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc))
            ],
            [],
            HorizonMonths: 3));

        Assert.Equal(5m, entry.CoberturaRiesgo);
        Assert.Equal(0m, entry.CoberturaVencidos);
        Assert.Equal(5m, entry.CoberturaPorVencer);
    }

    [Fact]
    public void Solicitud_auto_planificada_cuenta_como_registrada_sin_inflar_planificado()
    {
        // La auto-conciliación crea un plan espejo con las mismas fechas de la solicitud.
        // El espejo no es planificación local: cubre vía "Registrado", no vía "Planificado".
        var start = new DateOnly(2026, 11, 10);
        var end = new DateOnly(2026, 11, 14);
        var plan = new FunnelPlan(77, start, end, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), IsMirror: true);

        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 15),
            [new FifoSlice(17, new DateOnly(2026, 11, 30))],
            plans: [plan],
            requests: [Request(900, start, end, "approved", matchedPlanId: 77)]));

        Assert.Equal(0m, entry.Planificado);
        Assert.Equal(5m, entry.Registrado);
        Assert.Equal(0m, entry.RegistradoSinPlan);
        Assert.Equal(0m, entry.PlanesPendientes);
        Assert.Equal(12m, entry.Remanente); // cubre 5 de los 17 días en riesgo
        Assert.Equal(29.4m, entry.PorcentajeCobertura);
    }

    [Fact]
    public void Plan_local_sin_solicitud_buk_reporta_7_7_0_0()
    {
        var start = new DateOnly(2026, 11, 10);
        var end = new DateOnly(2026, 11, 16);
        var plan = new FunnelPlan(1, start, end, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));

        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 9),
            [new FifoSlice(7, new DateOnly(2026, 11, 30))],
            plans: [plan]));

        Assert.Equal(7m, entry.Necesario);
        Assert.Equal(7m, entry.Planificado);
        Assert.Equal(0m, entry.Registrado);
        Assert.Equal(0m, entry.Ejecutado);
        Assert.Equal(0m, entry.Remanente);
    }

    [Fact]
    public void Plan_local_registrado_en_buk_sin_gozar_reporta_7_7_7_0()
    {
        var start = new DateOnly(2026, 11, 10);
        var end = new DateOnly(2026, 11, 16);
        var plan = new FunnelPlan(1, start, end, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));

        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 9),
            [new FifoSlice(7, new DateOnly(2026, 11, 30))],
            plans: [plan],
            requests: [Request(1, start, end, "approved", matchedPlanId: 1)]));

        Assert.Equal(7m, entry.Necesario);
        Assert.Equal(7m, entry.Planificado);
        Assert.Equal(7m, entry.Registrado);
        Assert.Equal(0m, entry.Ejecutado);   // aprobada pero todavía no gozada
        Assert.Equal(0m, entry.Remanente);   // plan + registro no se duplican
        Assert.Equal(100m, entry.PorcentajeCobertura);
    }

    [Fact]
    public void Solicitud_cancelada_no_cuenta_como_registrada()
    {
        var start = new DateOnly(2026, 11, 10);
        var end = new DateOnly(2026, 11, 16);
        var plan = new FunnelPlan(1, start, end, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));

        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 20),
            [new FifoSlice(7, new DateOnly(2026, 11, 30))],
            plans: [plan],
            requests:
            [
                Request(1, start, end, "cancelled", matchedPlanId: 1),
                Request(2, start, end, "canceled", matchedPlanId: 1)
            ]));

        Assert.Equal(7m, entry.Planificado);
        Assert.Equal(0m, entry.Registrado);
        Assert.Equal(0m, entry.Remanente); // el plan local sigue cubriendo el riesgo
    }

    [Fact]
    public void Solicitud_buk_sin_plan_local_cubre_via_registrado()
    {
        var start = new DateOnly(2026, 11, 10);
        var end = new DateOnly(2026, 11, 16);
        var mirror = new FunnelPlan(9, start, end, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), IsMirror: true);

        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 20),
            [new FifoSlice(7, new DateOnly(2026, 11, 30))],
            plans: [mirror],
            requests: [Request(1, start, end, "approved", matchedPlanId: 9)]));

        Assert.Equal(7m, entry.Necesario);
        Assert.Equal(0m, entry.Planificado);   // no hay plan local
        Assert.Equal(7m, entry.Registrado);    // pero la solicitud BUK sí cubre
        Assert.Equal(0m, entry.Remanente);
        Assert.Equal(100m, entry.PorcentajeCobertura);
    }

    [Fact]
    public void Planificado_separa_la_porcion_de_riesgo_del_saldo_compartido()
    {
        // 2 días de riesgo + 25 disponibles. El plan de 10 días cubre primero los 2 de riesgo
        // y los otros 8 son saldo normal: el riesgo es un subconjunto del total.
        var start = new DateOnly(2026, 11, 10);
        var end = new DateOnly(2026, 11, 19);
        var plan = new FunnelPlan(1, start, end, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));

        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 9),
            [new FifoSlice(2, new DateOnly(2026, 11, 30)), new FifoSlice(25, null)],
            plans: [plan],
            requests: [Request(1, start, end, "approved", matchedPlanId: 1)]));

        Assert.Equal(2m, entry.Necesario);
        Assert.Equal(2m, entry.Planificado);
        Assert.Equal(10m, entry.PlanificadoTotal);
        Assert.Equal(2m, entry.Registrado);
        Assert.Equal(10m, entry.RegistradoTotal);
        Assert.Equal(27m, entry.SaldoTotal);
    }

    [Fact]
    public void Planes_y_solicitudes_fuera_del_mes_no_inflan_el_reporte()
    {
        var insideStart = new DateOnly(2026, 11, 10);
        var insideEnd = new DateOnly(2026, 11, 12);
        var outsideStart = new DateOnly(2026, 12, 1);
        var outsideEnd = new DateOnly(2026, 12, 5);
        var crossStart = new DateOnly(2026, 11, 28);
        var crossEnd = new DateOnly(2026, 12, 2);

        var insidePlan = new FunnelPlan(1, insideStart, insideEnd, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));
        var outsidePlan = new FunnelPlan(2, outsideStart, outsideEnd, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));
        var crossPlan = new FunnelPlan(3, crossStart, crossEnd, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));

        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 9),
            [new FifoSlice(17, new DateOnly(2026, 11, 30))],
            plans: [insidePlan, outsidePlan, crossPlan],
            requests:
            [
                Request(1, insideStart, insideEnd, "approved", matchedPlanId: 1),
                Request(2, outsideStart, outsideEnd, "approved", matchedPlanId: 2),
                Request(3, crossStart, crossEnd, "approved", matchedPlanId: 3)
            ]));

        // El plan/solicitud que cruza se reparte: 28–30/11 a noviembre y 01–04/12 a diciembre.
        // El que empieza en diciembre no aporta nada a noviembre.
        Assert.Equal(6m, entry.Planificado);
        Assert.Equal(6m, entry.PlanificadoTotal);
        Assert.Equal(2, entry.PlanesTotal);
        Assert.Equal(6m, entry.Registrado);
        Assert.Equal(6m, entry.RegistradoTotal);
    }

    [Fact]
    public void Plan_que_cruza_de_mes_se_reparte_en_los_dos_reportes()
    {
        var start = new DateOnly(2026, 11, 28);
        var end = new DateOnly(2026, 12, 4);
        var plan = new FunnelPlan(1, start, end, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));

        var noviembre = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 30),
            [new FifoSlice(10, new DateOnly(2026, 11, 30))],
            plans: [plan],
            requests: [Request(1, start, end, "approved", matchedPlanId: 1)]));

        var diciembre = IndicatorFunnelCalculator.Compute(Input(
            Diciembre,
            new DateOnly(2026, 12, 31),
            [new FifoSlice(4, new DateOnly(2026, 12, 4))],
            plans: [plan],
            requests: [Request(1, start, end, "approved", matchedPlanId: 1)]));

        Assert.Equal(3m, noviembre.PlanificadoTotal);
        Assert.Equal(3m, noviembre.RegistradoTotal);
        Assert.Equal(4m, diciembre.PlanificadoTotal);
        Assert.Equal(4m, diciembre.RegistradoTotal);
    }

    [Fact]
    public void Saldo_total_incluye_vencimientos_de_meses_posteriores()
    {
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 9),
            [
                new FifoSlice(5, new DateOnly(2026, 11, 30)),
                new FifoSlice(10, new DateOnly(2028, 1, 31))
            ]));

        Assert.Equal(5m, entry.Necesario);
        Assert.Equal(10m, entry.SinVencimiento);
        Assert.Equal(15m, entry.SaldoTotal);
    }

    // ---------- Reglas de riesgo ----------

    [Fact]
    public void Necesario_ignora_el_saldo_sin_vencimiento()
    {
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 15),
            [new FifoSlice(30, null)]));

        Assert.Equal(0m, entry.Necesario);
        Assert.Equal(30m, entry.SinVencimiento);
        Assert.False(entry.EsGoceNormal);
    }

    [Fact]
    public void Necesario_excluye_vencimientos_fuera_de_la_ventana()
    {
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 15),
            [new FifoSlice(30, new DateOnly(2027, 6, 1))],
            horizonDays: 90));

        Assert.Equal(0m, entry.Necesario);
        Assert.Equal(30m, entry.SinVencimiento);
    }

    [Fact]
    public void Necesario_incluye_los_vencimientos_de_la_ventana()
    {
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 15),
            [
                new FifoSlice(30, new DateOnly(2026, 11, 20)),
                new FifoSlice(20, new DateOnly(2027, 1, 15)),
                new FifoSlice(10, new DateOnly(2027, 6, 1))
            ],
            horizonDays: 90));

        Assert.Equal(50m, entry.Necesario);
        Assert.Equal(10m, entry.SinVencimiento);
    }

    [Fact]
    public void Remanente_nunca_es_mayor_al_riesgo_ni_negativo()
    {
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 15),
            [new FifoSlice(4, new DateOnly(2026, 11, 30)), new FifoSlice(25, null)],
            plans: [new FunnelPlan(1, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 13), new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc))]));

        Assert.Equal(4m, entry.Necesario);
        Assert.Equal(4m, entry.Planificado);       // de 12 días planificados, 4 tocan riesgo
        Assert.Equal(12m, entry.PlanificadoTotal);
        Assert.Equal(0m, entry.Remanente);
    }

    [Fact]
    public void Ejecutado_es_dinamico_hasta_hoy()
    {
        // Del 02 al 08 con hoy 05/11: solo cuentan 4 días.
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 5),
            [new FifoSlice(17, new DateOnly(2026, 11, 30))],
            requests: [Request(1, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 8))]));

        Assert.Equal(4m, entry.Ejecutado);
        Assert.Equal(4m, entry.EjecutadoTotal);
    }

    [Fact]
    public void Vacacion_futura_no_suma_gozado()
    {
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 9),
            [new FifoSlice(17, new DateOnly(2026, 11, 30))],
            requests: [Request(1, new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 30), "approved")]));

        Assert.Equal(0m, entry.Ejecutado);
        Assert.Equal(8m, entry.Registrado);
    }

    [Fact]
    public void Solo_las_conciliaciones_exactas_cuentan_como_registrado()
    {
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 9),
            [new FifoSlice(17, new DateOnly(2026, 11, 30))],
            requests:
            [
                Request(1, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 6), "approved", matchedExact: false),
                Request(2, new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 14), "approved", matchedExact: true, matchedPlanId: 9)
            ]));

        Assert.Equal(5m, entry.Registrado);
        Assert.Equal(5m, entry.RegistradoSinPlan);
    }

    [Fact]
    public void Solo_solicitudes_aprobadas_cuentan_como_confirmadas()
    {
        var start = new DateOnly(2026, 11, 10);
        var end = new DateOnly(2026, 11, 16);
        var plan = new FunnelPlan(1, start, end, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));

        var submitted = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 20),
            [new FifoSlice(7, new DateOnly(2026, 11, 30))],
            plans: [plan],
            requests: [Request(1, start, end, "submitted", matchedPlanId: 1)]));

        var preApproved = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 20),
            [new FifoSlice(7, new DateOnly(2026, 11, 30))],
            plans: [plan],
            requests: [Request(1, start, end, "pre_approved", matchedPlanId: 1)]));

        Assert.Equal(0m, submitted.Registrado);
        Assert.Equal(7m, submitted.Planificado);
        Assert.Equal(0m, preApproved.Registrado);
        Assert.Equal(7m, preApproved.Planificado);
    }

    [Fact]
    public void Planificar_y_confirmar_no_reducen_el_saldo_elegible()
    {
        var start = new DateOnly(2026, 12, 15);
        var end = new DateOnly(2026, 12, 19);
        var plan = new FunnelPlan(1, start, end, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));

        var entry = IndicatorFunnelCalculator.Compute(Input(
            Diciembre,
            new DateOnly(2026, 12, 1),
            [new FifoSlice(10, null)],
            plans: [plan],
            requests: [Request(1, start, end, "approved", matchedPlanId: 1)]));

        Assert.Equal(10m, entry.SaldoElegible);
        Assert.Equal(0m, entry.Ejecutado);
        Assert.Equal(0m, entry.EjecutadoTotal);
        Assert.Equal(5m, entry.PlanificadoTotal);
        Assert.Equal(5m, entry.RegistradoTotal);
    }

    [Fact]
    public void Goce_consume_primero_vencidos_y_luego_saldo_normal()
    {
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Diciembre,
            new DateOnly(2026, 12, 10),
            [
                new FifoSlice(5, new DateOnly(2026, 11, 30), AlwaysRisk: true, IgnoreExpirationCutoff: true),
                new FifoSlice(5, null)
            ],
            requests: [Request(1, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 7), "approved", matchedExact: false)]));

        Assert.Equal(5m, entry.Necesario);
        Assert.Equal(5m, entry.Ejecutado);       // primero consume los vencidos
        Assert.Equal(7m, entry.EjecutadoTotal);
        Assert.Equal(2m, entry.EjecutadoNormal); // el resto va al saldo normal
        Assert.Equal(10m, entry.SaldoElegible);
    }

    [Fact]
    public void Solo_truncos_no_generan_necesidad_ni_goce_aplicado()
    {
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Diciembre,
            new DateOnly(2026, 12, 10),
            [],
            requests: [Request(1, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5), "approved", matchedExact: false)]));

        Assert.Equal(0m, entry.Necesario);
        Assert.Equal(0m, entry.SaldoElegible);
        Assert.Equal(0m, entry.Ejecutado);
        Assert.Equal(0m, entry.EjecutadoTotal);
        Assert.Equal(0m, entry.RegistradoTotal);
    }

    // ---------- Dimensión general ----------

    [Fact]
    public void Fabrizio_sin_riesgo_pero_con_5_dias_gozados_entra_en_la_gestion_general()
    {
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 30),
            [new FifoSlice(30, null)],
            requests: [Request(1, new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 14))]));

        Assert.Equal(0m, entry.Necesario);
        Assert.Equal(0m, entry.Ejecutado);
        Assert.Equal(5m, entry.EjecutadoTotal);
        Assert.Equal(5m, entry.EjecutadoNormal);
        Assert.True(entry.EsGoceNormal);
    }

    [Fact]
    public void Cobertura_usa_la_union_de_plan_y_registro_sin_solape()
    {
        var plan = new FunnelPlan(1, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 10),
            new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 20),
            [new FifoSlice(30, new DateOnly(2026, 11, 30))],
            plans: [plan],
            requests: [Request(1, new DateOnly(2026, 11, 16), new DateOnly(2026, 11, 30), "approved", matchedPlanId: 1)]));

        Assert.Equal(10m, entry.Planificado);
        Assert.Equal(15m, entry.Registrado);
        Assert.Equal(25m, entry.CoberturaRiesgo);
        Assert.Equal(5m, entry.Remanente);
        Assert.Equal(83.3m, entry.PorcentajeCobertura);
    }

    [Fact]
    public void Cobertura_no_duplica_dias_con_solape_completo()
    {
        var start = new DateOnly(2026, 11, 10);
        var end = new DateOnly(2026, 11, 19);
        var plan = new FunnelPlan(1, start, end,
            new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 20),
            [new FifoSlice(30, new DateOnly(2026, 11, 30))],
            plans: [plan],
            requests: [Request(1, start, end, "approved", matchedPlanId: 1)]));

        Assert.Equal(10m, entry.Planificado);
        Assert.Equal(10m, entry.Registrado);
        Assert.Equal(10m, entry.CoberturaRiesgo);
        Assert.Equal(20m, entry.Remanente);
        Assert.Equal(33.3m, entry.PorcentajeCobertura);
    }

    [Fact]
    public void Cobertura_usa_la_union_con_solape_parcial()
    {
        var plan = new FunnelPlan(1, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 10),
            new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
        var entry = IndicatorFunnelCalculator.Compute(Input(
            Noviembre,
            new DateOnly(2026, 11, 20),
            [new FifoSlice(30, new DateOnly(2026, 11, 30))],
            plans: [plan],
            requests: [Request(1, new DateOnly(2026, 11, 6), new DateOnly(2026, 11, 20), "approved", matchedPlanId: 1)]));

        Assert.Equal(10m, entry.Planificado);
        Assert.Equal(15m, entry.Registrado);
        Assert.Equal(20m, entry.CoberturaRiesgo);
        Assert.Equal(10m, entry.Remanente);
        Assert.Equal(66.7m, entry.PorcentajeCobertura);
    }

    // ---------- Estado del colaborador ----------

    [Fact]
    public void El_estado_pasa_de_critico_a_cubierto_y_a_normal()
    {
        var critico = Row(necesario: 17, planificado: 0);
        Assert.Equal("critico", critico.Estado);
        Assert.Equal("Crítico", critico.EstadoLabel);

        var cubierto = Row(necesario: 17, planificado: 15);
        Assert.Equal("cubierto", cubierto.Estado);

        var mitigado = Row(necesario: 17, planificado: 17);
        Assert.Equal("cubierto", mitigado.Estado);

        var normal = Row(necesario: 0, planificado: 0);
        Assert.Equal("normal", normal.Estado);
        Assert.Equal("Normal", normal.EstadoLabel);
    }

    [Fact]
    public void Ciclo_v2_respeta_linea_base_horizonte_y_riesgo_de_transicion()
    {
        var baseline = new DateOnly(2026, 12, 15);
        var input = new FunnelInput(Enero, baseline,
        [
            new FifoSlice(1.125m, new DateOnly(2026, 12, 14)),
            new FifoSlice(2m, baseline),
            new FifoSlice(3m, new DateOnly(2026, 12, 31)),
            new FifoSlice(4m, new DateOnly(2027, 1, 1)),
            new FifoSlice(5m, new DateOnly(2027, 3, 31)),
            new FifoSlice(6m, new DateOnly(2027, 4, 1))
        ], [], [], HorizonMonths: 3, NeedReferenceDate: baseline);

        var result = IndicatorFunnelCalculator.Compute(input);

        Assert.Equal(1.125m, result.NecesarioVencido);
        Assert.Equal(9m, result.NecesarioPorVencer);
        Assert.Equal(10.125m, result.Necesario);
        Assert.Equal(5m, result.NecesarioTransicion);
    }

    [Fact]
    public void Acumulacion_protegida_separa_necesidad_Carry_y_no_fabrica_cobertura_critica()
    {
        var baseline = new DateOnly(2026, 12, 15);
        var start = new DateOnly(2027, 1, 1);
        var end = new DateOnly(2027, 1, 15);
        var entry = IndicatorFunnelCalculator.Compute(new FunnelInput(
            Enero, baseline,
            [
                new FifoSlice(14m, new DateOnly(2027, 1, 15), AlwaysRisk: true,
                    IgnoreExpirationCutoff: true, Period: "2024-2025", BagType: "Legales_Acumuladas",
                    IsProtectedAccumulation: true),
                new FifoSlice(5m, new DateOnly(2027, 3, 31), Period: "2025-2026", BagType: "Legales")
            ],
            [new FunnelPlan(1, start, end, new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc))],
            [], HorizonMonths: 3, NeedReferenceDate: baseline));

        Assert.Equal(5m, entry.Necesario);
        Assert.Equal(19m, entry.NecesarioOperativoCarry);
        Assert.Equal(1m, entry.Planificado);
        Assert.Equal(15m, entry.PlanificadoTotal);
        Assert.Equal(1m, entry.CoberturaRiesgo);
    }

    private static IndicatorEmployeeRowDto Row(decimal necesario, decimal planificado) =>
        new(1, "Bianco Fidel", "bianco@ibr.pe", "Tecnología", "Analista",
            necesario, planificado, 0, 0, planificado, 0, 0, 0, 0, necesario <= 0,
            CoberturaRiesgo: planificado);
}
