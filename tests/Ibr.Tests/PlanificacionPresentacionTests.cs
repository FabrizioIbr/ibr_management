using Ibr.Application.Vacations.Planning;
using Ibr.Application.Vacations.Planning.Contratos;
using Ibr.Web.Components.Portals.ControlVacaciones;

namespace Ibr.Tests;

public sealed class PlanificacionPresentacionTests
{
    private static MesPlanVm Mes(
        int year,
        int month,
        string? zona,
        decimal minimo = 0m,
        decimal siguiente = 0m,
        bool habilitado = true,
        bool cubierto = false,
        DateOnly? vence = null,
        decimal porCubrir = 0m) =>
        new(
            year,
            month,
            $"{month:00}/{year}",
            0m,
            0m,
            0m,
            0m,
            false,
            false,
            true,
            false,
            null,
            RiskDate: vence,
            Zona: zona,
            IsMonthCovered: cubierto,
            MinimoEsteMes: minimo,
            MinimoMesSiguiente: siguiente,
            Habilitado: habilitado,
            DiasPorCubrir: porCubrir);
    [Fact]
    public void Marcell_enero_sin_etiqueta_febrero_planifica_pronto_y_marzo_aviso()
    {
        var months = new[]
        {
            Mes(2026, 11, null, habilitado: false),
            Mes(2026, 12, MotorRitmoForma.ModoCubierto, 6m, 3m, cubierto: true),
            Mes(2027, 1, MotorRitmoForma.ModoLibre, 3m, 4m),
            Mes(2027, 2, MotorRitmoForma.ModoUltimoMesLibre, 4m, 6m),
            Mes(2027, 3, MotorRitmoForma.ModoObligatoria, 6m, 11m)
        };

        var visibilidad = PlanningVisibility.Calcular(
            months,
            month => month.Month == 12);

        Assert.Equal(TipoVisibilidadMes.Apagado, visibilidad[0].Tipo);
        Assert.Equal(TipoVisibilidadMes.ConPlanes, visibilidad[1].Tipo);
        Assert.Equal(TipoVisibilidadMes.Normal, visibilidad[2].Tipo);
        Assert.Equal(TipoVisibilidadMes.Accion, visibilidad[3].Tipo);
        Assert.Equal("Último mes flexible", visibilidad[3].Etiqueta);
        Assert.Equal(TipoVisibilidadMes.Aviso, visibilidad[4].Tipo);
        Assert.Contains("mínimo 6", visibilidad[4].Aviso);
    }

    [Fact]
    public void Vencimiento_muestra_dias_por_cubrir_no_el_minimo()
    {
        var month = Mes(
            2027,
            3,
            MotorRitmoForma.ModoObligatoria,
            minimo: 30m,
            vence: new DateOnly(2027, 3, 28),
            porCubrir: 17m);

        var visibilidad = PlanningVisibility.Para([month], month, tieneBloques: false);

        Assert.Equal(TipoVisibilidadMes.Vencimiento, visibilidad.Tipo);
        Assert.Contains("17", visibilidad.Vencimiento);
        Assert.DoesNotContain("30", visibilidad.Vencimiento);
    }

    [Fact]
    public void Impacto_bloqueo_usa_minimo_y_ofrece_boton()
    {
        var month = Mes(2027, 3, MotorRitmoForma.ModoObligatoria, 6m, 11m);
        var impacto = new ImpactoPlan(
            4,
            [new DateOnly(2027, 3, 1)],
            [
                new ImpactoMesSimulacion(
                    new DateOnly(2027, 3, 1), 4, 6m, false, 0m,
                    MinimoEsteMes: 6m, MinimoMesSiguiente: 8m),
                new ImpactoMesSimulacion(
                    new DateOnly(2027, 4, 1), 0, 8m, false, 0m,
                    MinimoEsteMes: 8m)
            ],
            7m,
            4,
            [],
            [],
            []);

        var resultado = PlanningImpactPresentation.Crear(month, impacto);

        Assert.NotNull(resultado);
        Assert.Equal(VarianteImpacto.Bloqueo, resultado.Variante);
        Assert.Equal("Usar 6 días", resultado.BotonTexto);
        Assert.Equal(4m, resultado.DiasTomados);
        Assert.Equal(7m, resultado.DiasPorCubrir);
        Assert.Contains("pasa de 11 a 8", resultado.Comparativo);
    }

    [Fact]
    public void Impacto_ultimo_mes_no_inventa_siguiente()
    {
        var month = Mes(2027, 4, MotorRitmoForma.ModoObligatoria, 30m, 0m);
        var impacto = new ImpactoPlan(
            3,
            [new DateOnly(2027, 4, 1)],
            [new ImpactoMesSimulacion(
                new DateOnly(2027, 4, 1), 3, 30m, false, 0m,
                MinimoEsteMes: 30m)],
            27m,
            1,
            [],
            [],
            []);

        var resultado = PlanningImpactPresentation.Crear(month, impacto);

        Assert.NotNull(resultado);
        Assert.Null(resultado.MesSiguiente);
        Assert.DoesNotContain("Desde", resultado.Comparativo);
        Assert.DoesNotContain("El mínimo", resultado.Comparativo);
    }

    [Fact]
    public void Impacto_libre_anticipado_es_impacto_y_mas_del_minimo_es_alivio()
    {
        var month = Mes(2027, 2, MotorRitmoForma.ModoUltimoMesLibre, 4m, 6m);
        var impacto = new ImpactoPlan(
            2,
            [new DateOnly(2027, 2, 1)],
            [new ImpactoMesSimulacion(
                new DateOnly(2027, 2, 1), 2, 4m, false, 0m,
                MinimoEsteMes: 4m, MinimoMesSiguiente: 5m)],
            8m,
            4,
            [],
            [],
            []);

        var anticipado = PlanningImpactPresentation.Crear(month, impacto);
        Assert.NotNull(anticipado);
        Assert.Equal(VarianteImpacto.Impacto, anticipado.Variante);

        var suficiente = PlanningImpactPresentation.Crear(
            month with { Zona = MotorRitmoForma.ModoLibre },
            impacto with { DiasBloque = 7 });
        Assert.NotNull(suficiente);
        Assert.Equal(VarianteImpacto.Alivio, suficiente.Variante);
    }

    [Fact]
    public void Mensaje_de_bloqueo_es_contextual_y_no_contradice_zonas_flexibles()
    {
        var obligatoria = Mes(2027, 2, MotorRitmoForma.ModoObligatoria, 6m, 8m);
        var mensaje = PlanningCenterPresenter.MinimumGuardMessage(obligatoria, 5m, 6m);

        Assert.NotNull(mensaje);
        Assert.Contains("Debes planificar al menos 6 días", mensaje);
        Assert.Contains("Te faltan 1 días", mensaje);
        Assert.DoesNotContain("permite elegir", mensaje);

        var libre = Mes(2027, 2, MotorRitmoForma.ModoLibre, 6m, 8m);
        Assert.Null(PlanningCenterPresenter.MinimumGuardMessage(libre, 5m, 6m));
    }

    [Fact]
    public void Cuenta_visible_cumple_invariante_con_simulacion()
    {
        var entrada = new EntradaRitmo(
            new DateOnly(2026, 11, 29),
            new DateOnly(2027, 5, 1),
            30m,
            30m,
            Nivel: "operativo");
        var impacto = MotorRitmoForma.SimularPlan(new EntradaSimulacion(
            entrada,
            [new BloqueSimulacion(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3))],
            []));
        var month = Mes(2026, 12, MotorRitmoForma.ModoLibre, minimo: 6m, siguiente: 8m, porCubrir: 30m);

        var cuenta = PlanningImpactPresentation.Crear(month, impacto, porCubrirHoy: 30m);

        Assert.NotNull(cuenta);
        Assert.Equal(30m, cuenta.PorCubrirHoy);
        Assert.Equal(3m, cuenta.DiasTomados);
        Assert.Equal(27m, cuenta.DiasPorCubrir);
        Assert.Equal(cuenta.PorCubrirHoy - cuenta.DiasTomados, cuenta.DiasPorCubrir);

        var marcellEntrada = new EntradaRitmo(
            new DateOnly(2026, 11, 29),
            new DateOnly(2027, 4, 28),
            11m,
            11m,
            Nivel: "operativo");
        var marcellImpacto = MotorRitmoForma.SimularPlan(new EntradaSimulacion(
            marcellEntrada,
            [new BloqueSimulacion(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3))],
            []));
        var marcellMonth = Mes(2026, 12, MotorRitmoForma.ModoLibre, minimo: 3m, siguiente: 3m, porCubrir: 11m);
        var marcellCuenta = PlanningImpactPresentation.Crear(marcellMonth, marcellImpacto, porCubrirHoy: 11m);

        Assert.NotNull(marcellCuenta);
        Assert.Equal(11m, marcellCuenta.PorCubrirHoy);
        Assert.Equal(8m, marcellCuenta.DiasPorCubrir);
        Assert.Equal(marcellCuenta.PorCubrirHoy - marcellCuenta.DiasTomados, marcellCuenta.DiasPorCubrir);
    }

    [Fact]
    public void Recomendacion_total_descuenta_cobertura_una_sola_vez()
    {
        var month = Mes(2026, 12, MotorRitmoForma.ModoLibre, minimo: 3m) with
        {
            Recomendado = 8m,
            CoveredDays = 4m
        };

        Assert.Equal(8m, month.ObjetivoRecomendado);
        Assert.Equal(4m, month.DiasPendientesObjetivo);
        Assert.Equal(4m, month.CoveredDays);
    }

    [Fact]
    public void Objetivo_cubierto_no_ofrece_dias_adicionales_como_obligacion()
    {
        var month = Mes(2026, 12, MotorRitmoForma.ModoCubierto, minimo: 6m, cubierto: true) with
        {
            Recomendado = 6m,
            CoveredDays = 6m
        };

        Assert.Equal(0m, month.DiasPendientesObjetivo);
    }

    [Fact]
    public void Textos_de_presentacion_no_usan_terminos_internos()
    {
        var mensajes = new[]
        {
            PlanningVisibility.Mensaje(MotorRitmoForma.ModoUltimoMesLibre, 4m),
            PlanningVisibility.Mensaje(MotorRitmoForma.ModoObligatoria, 6m)
        };

        foreach (var mensaje in mensajes)
        {
            Assert.NotNull(mensaje);
            Assert.DoesNotContain("piso", mensaje, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("zona", mensaje, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("holgura", mensaje, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("tramo", mensaje, StringComparison.OrdinalIgnoreCase);
        }

    }


    [Fact]
    public void Ui_no_contiene_caracter_de_reemplazo()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "Ibr.Web")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var web = Path.Combine(root.FullName, "src", "Ibr.Web");
        var archivos = Directory
            .EnumerateFiles(web, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)
                           || path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                           || path.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));

        foreach (var archivo in archivos)
        {
            var texto = File.ReadAllText(archivo);
            Assert.DoesNotContain('\uFFFD', texto);
        }
    }
}
