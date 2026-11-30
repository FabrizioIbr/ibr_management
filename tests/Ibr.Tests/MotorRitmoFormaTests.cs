using Ibr.Application.Vacations.Planning;
using Ibr.Application.Vacations.Planning.Contratos;

namespace Ibr.Tests;

public sealed class MotorRitmoFormaTests
{
    private static readonly DateOnly Referencia = new(2026, 11, 29);
    private static readonly DateOnly Limite = new(2027, 4, 28);

    private static EntradaRitmo Entrada(
        decimal s,
        DateOnly? referencia = null,
        DateOnly? limite = null,
        decimal saldo = 30m,
        string? nivel = "operativo",
        decimal tasa = 2.5m) =>
        new(referencia ?? Referencia, limite ?? Limite, s, saldo, nivel, TasaDevengoMensual: tasa);

    private static EntradaSimulacion Simulacion(EntradaRitmo baseRitmo, params BloqueSimulacion[] bloques) =>
        new(baseRitmo, bloques, []);

    [Fact]
    public void A_caso_referencia_02_12_10_12()
    {
        var impacto = MotorRitmoForma.SimularPlan(Simulacion(
            Entrada(27m),
            new BloqueSimulacion(new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 10))));

        Assert.Equal(9, impacto.DiasBloque);
        Assert.Equal(18m, impacto.SPosterior);
        Assert.Equal(4, impacto.MPosterior);
        Assert.Equal([5m, 6m, 9m, 18m], impacto.CurvaPosterior.Select(item => item.Piso));
        Assert.Equal(6m, impacto.Meses.Single(item => item.Mes == new DateOnly(2026, 12, 1)).Piso);
        Assert.True(impacto.Meses.Single(item => item.Mes == new DateOnly(2026, 12, 1)).Cumple);
        Assert.Equal(3m, impacto.Meses.Single(item => item.Mes == new DateOnly(2026, 12, 1)).Excedente);
        Assert.DoesNotContain(impacto.Advertencias, item => item.Codigo is "BLOQUES_CONTIGUOS" or "CUOTA_FORMA_CUMPLIDA");
    }

    [Fact]
    public void B_Marcell_S12_subgerencia_abril_reduccion_ultimo_marzo()
    {
        var r = MotorRitmoForma.Calcular(Entrada(12m, nivel: "subgerencia"));

        Assert.Equal([3m, 3m, 4m, 6m, 12m], r.CurvaPiso.Select(item => item.Piso));
        Assert.Equal(MotorRitmoForma.ModoReduccion, r.CurvaPiso[^1].Zona);
        Assert.Equal(new DateOnly(2027, 3, 1), r.UltimoMesRecuperable);
    }

    [Fact]
    public void C_Erick_S22_M1_queda_libre_por_piso_mayor_15()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            22m,
            referencia: new DateOnly(2027, 4, 1),
            limite: new DateOnly(2027, 4, 28),
            nivel: "subgerencia"));

        Assert.Equal(1, r.M);
        Assert.Equal(MotorRitmoForma.ModoLibre, r.Modo);
        var punto = r.CurvaPiso.Single();
        Assert.Equal(8m, punto.Recomendado);
        Assert.Equal(0m, punto.Obligatorio);
        Assert.Equal(12m, r.PerdidaEstimada);
        Assert.Equal("LIBRE", r.MensajePrincipal.Codigo);
    }

    [Fact]
    public void D_bloque_que_cruza_meses_reparte_por_mes()
    {
        var impacto = MotorRitmoForma.SimularPlan(Simulacion(
            Entrada(27m),
            new BloqueSimulacion(new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 5))));

        Assert.Equal(9, impacto.DiasBloque);
        Assert.Equal(4, impacto.Meses.Single(item => item.Mes == new DateOnly(2026, 12, 1)).Tomados);
        Assert.Equal(5, impacto.Meses.Single(item => item.Mes == new DateOnly(2027, 1, 1)).Tomados);
        Assert.Contains(new DateOnly(2026, 12, 1), impacto.MesesAfectados);
        Assert.Contains(new DateOnly(2027, 1, 1), impacto.MesesAfectados);
    }

    [Fact]
    public void E_dos_bloques_mismo_mes_suman_al_piso()
    {
        var impacto = MotorRitmoForma.SimularPlan(Simulacion(
            Entrada(27m),
            new BloqueSimulacion(new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 5)),
            new BloqueSimulacion(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 13))));

        Assert.Equal(8, impacto.Meses.Single(item => item.Mes == new DateOnly(2026, 12, 1)).Tomados);
    }

    [Fact]
    public void F_operativo_sin_tope_nunca_reduccion_salvo_inviable()
    {
        var r = MotorRitmoForma.Calcular(Entrada(27m, nivel: "operativo"));

        Assert.Equal(MotorRitmoForma.ModoUltimoMesLibre, r.CurvaPiso[0].Zona);
        Assert.DoesNotContain(r.CurvaPiso, item => item.Zona == MotorRitmoForma.ModoReduccion && item.Piso <= 15m);
        Assert.Equal(MotorRitmoForma.ModoReduccion, r.CurvaPiso[^1].Zona);
    }

    [Fact]
    public void G_mes_actual_3_25_29_noviembre()
    {
        var d3 = MotorRitmoForma.Calcular(Entrada(27m, referencia: new DateOnly(2026, 11, 3)));
        var d25 = MotorRitmoForma.Calcular(Entrada(27m, referencia: new DateOnly(2026, 11, 25)));
        var d29 = MotorRitmoForma.Calcular(Entrada(27m, referencia: new DateOnly(2026, 11, 29)));

        Assert.Equal(6, d3.M);
        Assert.Equal(6, d25.M);
        Assert.Equal(5, d29.M);
    }

    [Fact]
    public void H_crear_y_editar_mismo_plan_mismo_resultado_en_motor_puro()
    {
        var baseRitmo = Entrada(27m);
        var crear = MotorRitmoForma.SimularPlan(new EntradaSimulacion(
            baseRitmo,
            [new BloqueSimulacion(new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 10))],
            []));
        var editar = MotorRitmoForma.SimularPlan(new EntradaSimulacion(
            baseRitmo,
            [new BloqueSimulacion(new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 10), Id: 99)],
            []));

        Assert.Equal(crear.SPosterior, editar.SPosterior);
        Assert.Equal(crear.DeltaPiso.Select(item => item.Delta), editar.DeltaPiso.Select(item => item.Delta));
        Assert.Equal(crear.Advertencias.Select(item => item.Codigo), editar.Advertencias.Select(item => item.Codigo));
    }

    [Fact]
    public void I_fecha_anterior_a_referencia_solo_advertencia()
    {
        var impacto = MotorRitmoForma.SimularPlan(Simulacion(
            Entrada(27m),
            new BloqueSimulacion(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 5))));

        Assert.Contains(impacto.Advertencias, item => item.Codigo == "FECHA_ANTERIOR_REFERENCIA");
    }

    [Fact]
    public void Marcell_sin_planes_y_con_existentes_16d()
    {
        var baseRitmo = Entrada(27m, saldo: 27m, nivel: "subgerencia");
        var sinPlanes = MotorRitmoForma.Calcular(baseRitmo);

        Assert.Equal([6m, 7m, 9m, 14m, 27m], sinPlanes.CurvaPiso.Select(item => item.Piso));
        Assert.Equal(
            ["UltimoMesLibre", "Obligatoria", "Obligatoria", "Reduccion", "Reduccion"],
            sinPlanes.CurvaPiso.Select(item => item.Zona));
        Assert.Equal([0m, 7m, 9m, 0m, 0m], sinPlanes.CurvaPiso.Select(item => item.Obligatorio));
        Assert.Equal([5m, 5m, 5m, 5m, 0m], sinPlanes.CurvaPiso.Select(item => item.Eleccion));

        var conPlanes = MotorRitmoForma.SimularPlan(new EntradaSimulacion(
            baseRitmo,
            [],
            [
                new BloqueSimulacion(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15)),
                new BloqueSimulacion(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 1))
            ]));

        Assert.Equal(11m, conPlanes.SPosterior);
        Assert.Equal([6m, 3m, 4m, 6m, 11m], conPlanes.Meses.Select(item => item.Piso));
        Assert.Equal([0m, 0m, 0m, 6m, 0m], conPlanes.Meses.Select(item => item.Obligatorio));
        Assert.Equal([15, 1, 0, 0, 0], conPlanes.Meses.Select(item => item.DiasExistentes));
        Assert.Equal(
            ["Cubierto", "Libre", "UltimoMesLibre", "Obligatoria", "Reduccion"],
            conPlanes.Meses.Select(item => item.Zona));
        Assert.Equal([0m, 5m, 5m, 5m, 0m], conPlanes.Meses.Select(item => item.Eleccion));
    }

    [Fact]
    public void K_eleccion_no_ofrece_dias_inexistentes()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            2m,
            referencia: new DateOnly(2027, 4, 1),
            limite: new DateOnly(2027, 4, 28)));

        var punto = r.CurvaPiso.Single();
        Assert.Equal(2m, punto.Piso);
        Assert.Equal(0m, punto.Eleccion);
        Assert.Equal(0m, r.EleccionActual);
    }

    [Fact]
    public void N_S27_M4_K8_obligatoria_piso7()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            27m,
            referencia: new DateOnly(2026, 11, 29),
            limite: new DateOnly(2027, 3, 28)));

        Assert.Equal(4, r.M);
        Assert.Equal(4, r.N);
        Assert.Equal(0, r.Holgura);
        Assert.Equal(MotorRitmoForma.ModoObligatoria, r.CurvaPiso[0].Zona);
        Assert.Equal(7m, r.CurvaPiso[0].Piso);
    }

    [Fact]
    public void O_S5_M2_ultimo_mes_libre_permite_bajo_piso()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            5m,
            referencia: new DateOnly(2027, 3, 1),
            limite: new DateOnly(2027, 4, 28)));

        Assert.Equal(2, r.M);
        Assert.Equal(1, r.N);
        Assert.Equal(1, r.Holgura);
        Assert.Equal(MotorRitmoForma.ModoUltimoMesLibre, r.CurvaPiso[0].Zona);
        Assert.Equal(3m, r.CurvaPiso[0].Piso);
        Assert.Equal(5m, r.CurvaPiso[^1].Piso);
        Assert.Equal("ULTIMO_MES_LIBRE", r.MensajePrincipal.Codigo);
    }

    [Fact]
    public void P_S30_M12_libre_hasta_mes_8_y_obligatoria_en_mes_9()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            30m,
            referencia: new DateOnly(2026, 5, 1),
            limite: new DateOnly(2027, 4, 30)));

        Assert.Equal(12, r.M);
        Assert.Equal(4, r.N);
        Assert.Equal(8, r.Holgura);
        Assert.Equal(MotorRitmoForma.ModoLibre, r.CurvaPiso[0].Zona);
        Assert.Equal(new DateOnly(2026, 12, 1), r.FechaLimite);
        Assert.Equal(MotorRitmoForma.ModoObligatoria, r.CurvaPiso[8].Zona);
        Assert.Equal(8m, r.CurvaPiso[0].Recomendado);
    }

    [Fact]
    public void Q_S15_M8_libre()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            15m,
            referencia: new DateOnly(2026, 5, 1),
            limite: new DateOnly(2026, 12, 31)));

        Assert.Equal(8, r.M);
        Assert.Equal(MotorRitmoForma.ModoLibre, r.CurvaPiso[0].Zona);
        Assert.True(r.Holgura >= 2);
    }

    [Fact]
    public void R_gerencia_K7_S27_M4_obligatoria()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            27m,
            referencia: new DateOnly(2026, 11, 29),
            limite: new DateOnly(2027, 3, 28),
            nivel: "gerencia"));

        Assert.Equal(7, r.K);
        Assert.Equal(4, r.N);
        Assert.Equal(0, r.Holgura);
        Assert.Equal(MotorRitmoForma.ModoObligatoria, r.CurvaPiso[0].Zona);
    }

    [Fact]
    public void S_reduccion_tiene_prioridad_sobre_holgura()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            45m,
            referencia: new DateOnly(2026, 11, 29),
            limite: new DateOnly(2027, 3, 28),
            nivel: "subgerencia"));

        Assert.Equal(4, r.M);
        Assert.Equal(MotorRitmoForma.ModoReduccion, r.CurvaPiso[0].Zona);
    }

    [Fact]
    public void T_S0_cubierto()
    {
        var r = MotorRitmoForma.Calcular(Entrada(0m));

        Assert.Equal(0m, r.S);
        Assert.Equal(0m, r.PisoActual);
        Assert.Equal(MotorRitmoForma.ModoCubierto, r.CurvaPiso[0].Zona);
        Assert.Equal("CUBIERTO", r.MensajePrincipal.Codigo);
    }

    [Fact]
    public void U_Marcell_S11_M5_zonas_por_mes()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            11m,
            referencia: new DateOnly(2026, 11, 29),
            limite: new DateOnly(2027, 4, 28),
            nivel: "subgerencia"));

        Assert.Equal(5, r.M);
        Assert.Equal(2, r.N);
        Assert.Equal(3, r.Holgura);
        Assert.Equal(
            ["Libre", "Libre", "UltimoMesLibre", "Obligatoria", "Reduccion"],
            r.CurvaPiso.Select(item => item.Zona));
        Assert.Equal(new DateOnly(2027, 2, 1), r.FechaLimite);
    }

    [Fact]
    public void Marcia_S30_limite_01_05_excluye_mayo_y_da_M5()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            30m,
            referencia: new DateOnly(2026, 11, 29),
            limite: new DateOnly(2027, 5, 1),
            nivel: "operativo"));

        Assert.Equal(5, r.M);
        Assert.Equal(6m, r.CurvaPiso[0].Piso);
        Assert.Equal(5, r.CurvaPiso.Count);
        Assert.Equal(new DateOnly(2027, 4, 1), r.CurvaPiso[^1].Mes);
        Assert.DoesNotContain(r.CurvaPiso, item => item.Mes.Month == 5);
        Assert.Equal(30m, r.CurvaPiso[^1].Piso);
        Assert.Equal(MotorRitmoForma.ModoReduccion, r.CurvaPiso[^1].Zona);
        Assert.Equal(15m, r.CurvaPiso[^1].Recomendado);
    }

    [Fact]
    public void V_plan_grande_temprano_aumenta_holgura()
    {
        var entrada = Entrada(
            30m,
            referencia: new DateOnly(2026, 5, 1),
            limite: new DateOnly(2027, 4, 30));
        var sinPlan = MotorRitmoForma.SimularPlan(Simulacion(entrada));
        var conPlan = MotorRitmoForma.SimularPlan(Simulacion(
            entrada,
            new BloqueSimulacion(new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 10))));

        Assert.True(conPlan.Meses[1].HolguraMeses > sinPlan.Meses[1].HolguraMeses);
        Assert.Equal(20m, conPlan.SPosterior);
    }

    [Fact]
    public void W_Marcell_operativo_no_muestra_reduccion_en_abril()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            11m,
            referencia: new DateOnly(2026, 11, 29),
            limite: new DateOnly(2027, 4, 28),
            nivel: "operativo"));

        Assert.Equal(MotorRitmoForma.ModoObligatoria, r.CurvaPiso[^1].Zona);
        Assert.DoesNotContain(r.CurvaPiso, item => item.Zona == MotorRitmoForma.ModoReduccion);
    }

    [Fact]
    public void Adelanto_sin_saldo_usable_entra_en_modo_adelanto()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            20m,
            referencia: new DateOnly(2027, 1, 1),
            limite: new DateOnly(2027, 12, 31),
            saldo: 0m));

        Assert.Equal(MotorRitmoForma.ModoAdelanto, r.Modo);
        Assert.NotNull(r.Adelanto);
        Assert.Equal(0m, r.PisoActual);
        Assert.Equal("ADELANTO", r.MensajePrincipal.Codigo);
    }

    [Fact]
    public void Empleado_6887_22d_1mes_sin_piso()
    {
        var r = MotorRitmoForma.Calcular(Entrada(
            22m,
            referencia: new DateOnly(2027, 4, 1),
            limite: new DateOnly(2027, 4, 28),
            nivel: "operativo"));

        Assert.Equal(1, r.M);
        Assert.Equal("Libre", r.CurvaPiso.Single().Zona);
        Assert.Equal(0m, r.CurvaPiso.Single().Obligatorio);
        Assert.Equal("LIBRE", r.MensajePrincipal.Codigo);
        Assert.Equal(MotorRitmoForma.ModoLibre, r.Modo);
    }

    [Fact]
    public void Sin_reduccion_no_sugiere_la_fecha_limite()
    {
        var r = MotorRitmoForma.Calcular(Entrada(27m, nivel: "operativo"));

        Assert.NotEqual("RECUPERABLE", r.MensajePrincipal.Codigo);
        Assert.Equal("ULTIMO_MES_LIBRE", r.MensajePrincipal.Codigo);
    }

    [Fact]
    public void J_determinismo_y_pureza()
    {
        var a = MotorRitmoForma.Calcular(Entrada(27m));
        var b = MotorRitmoForma.Calcular(Entrada(27m));
        var c = MotorRitmoForma.SimularPlan(Simulacion(
            Entrada(27m),
            new BloqueSimulacion(new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 10))));

        Assert.Equal(a.M, b.M);
        Assert.Equal(a.PisoActual, b.PisoActual);
        Assert.Equal(18m, c.SPosterior);
    }
}


