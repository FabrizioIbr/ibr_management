using Ibr.Web.Components.Portals.ControlVacaciones;
using System.Text.RegularExpressions;

namespace Ibr.Tests;

public sealed class PlanningSelectionStateTests
{
    [Fact]
    public void Duracion_y_fechas_se_derivan_de_la_misma_seleccion()
    {
        var start = new DateOnly(2027, 4, 5);
        var endFor15Days = PlanningSelectionState.EndForDuration(start, 15);

        Assert.Equal(new DateOnly(2027, 4, 19), endFor15Days);
        Assert.Equal(15, PlanningSelectionState.Duration(start, endFor15Days));
        Assert.Equal(8, PlanningSelectionState.Duration(start, new DateOnly(2027, 4, 12)));
        Assert.Equal(0, PlanningSelectionState.Duration(start, new DateOnly(2027, 4, 4)));
    }

    [Fact]
    public void Regularizacion_individual_calcula_fecha_fin_sin_recortarla_al_vencimiento_del_periodo()
    {
        var start = new DateOnly(2027, 1, 1);
        var expiration = new DateOnly(2026, 12, 31);

        Assert.Equal(new DateOnly(2027, 1, 10),
            PlanningSelectionState.EndForDuration(start, 10, expiration, constrainToPeriod: false));
    }

    [Fact]
    public void Plan_conjunto_conserva_el_limite_de_fecha_del_periodo()
    {
        var start = new DateOnly(2026, 12, 25);
        var expiration = new DateOnly(2026, 12, 31);

        Assert.Equal(expiration,
            PlanningSelectionState.EndForDuration(start, 10, expiration, constrainToPeriod: true));
    }

    [Fact]
    public void Matriz_y_detalle_comparten_el_calculo_de_duracion_directa_y_botones()
    {
        var root = FindRepositoryRoot();
        var planner = File.ReadAllText(Path.Combine(root,
            "src", "Ibr.Web", "Components", "Portals", "ControlVacaciones", "PlanificacionColaborador.razor"));
        var matrix = File.ReadAllText(Path.Combine(root,
            "src", "Ibr.Web", "Components", "Portals", "ControlVacaciones", "VacationBalances.razor"));

        Assert.Contains("ValueChanged=\"SetQuickDaysAsync\"", planner);
        Assert.Contains("ChangeDaysAsync(-1)", planner);
        Assert.Contains("ChangeDaysAsync(1)", planner);
        Assert.Contains("PlanningSelectionState.EndForDuration(", planner);
        Assert.Contains("QuickPlanningMode)] = true", matrix);
        Assert.Contains("@page \"/control-vacaciones/planificacion/{EmployeeId:int}\"", planner);
    }

    [Fact]
    public void Una_respuesta_anterior_no_es_actual_despues_de_iniciar_otra_simulacion()
    {
        var gate = new PlanningSimulationRequestGate();
        var first = gate.Begin();
        var second = gate.Begin();

        Assert.False(gate.IsCurrent(first));
        Assert.True(gate.IsCurrent(second));
    }

    [Fact]
    public void Navegacion_principal_muestra_exactamente_las_tres_pestanas_aprobadas()
    {
        var root = FindRepositoryRoot();
        var markup = File.ReadAllText(Path.Combine(root,
            "src", "Ibr.Web", "Components", "Portals", "ControlVacaciones", "VacationBalances.razor"));
        var navigation = Regex.Match(markup,
            "<div class=\"primary-tabs\".*?</div>", RegexOptions.Singleline).Value;
        Assert.Collection(Regex.Matches(navigation, "<button\\b.*?</button>", RegexOptions.Singleline).Cast<Match>(),
            button => Assert.Contains("Estado actual", button.Value),
            button => Assert.Contains("Planificación", button.Value),
            button => Assert.Contains("Solicitudes pendientes", button.Value));
        Assert.Single(Regex.Matches(markup, "<RadzenTabsItem Text=\"Solicitudes pendientes\">").Cast<Match>());
    }

    [Fact]
    public void Estado_actual_no_carga_matriz_y_la_navegacion_la_carga_bajo_demanda()
    {
        var root = FindRepositoryRoot();
        var markup = File.ReadAllText(Path.Combine(root,
            "src", "Ibr.Web", "Components", "Portals", "ControlVacaciones", "VacationBalances.razor"));
        var load = Regex.Match(markup, "private async Task LoadAsync\\(\\).*?(?=private async Task SelectTabAsync)", RegexOptions.Singleline).Value;
        var select = Regex.Match(markup, "private async Task SelectTabAsync\\(int tab\\).*?(?=private Task OnMainTabChangedAsync)", RegexOptions.Singleline).Value;

        Assert.Contains("GetBalancesAsync", load);
        Assert.DoesNotContain("GetMatrizAsync", load);
        Assert.Contains("if (tab == 1) await LoadMatrixAsync()", select);
        Assert.Contains("if (matrixLoaded || matrixLoading", markup);
    }

    [Fact]
    public void Drawer_muestra_selector_compacto_y_un_solo_resumen_sin_accesos_rapidos()
    {
        var root = FindRepositoryRoot();
        var markup = File.ReadAllText(Path.Combine(root,
            "src", "Ibr.Web", "Components", "Portals", "ControlVacaciones", "PlanificacionColaborador.razor"));

        Assert.Contains("FIFO @(SelectedAlternative is null ? \"estimado\" : \"atribuido\")", markup);
        Assert.Contains("<RadzenNumeric TValue=\"int\"", markup);
        Assert.Contains("DistributionOption(", markup);
        Assert.Contains("alternative,", markup);
        Assert.Contains("DistributionIcon", markup);
        Assert.Contains("fractionationPending", markup);
        Assert.Contains("Verificando disponibilidad…", markup);
        Assert.Contains("disabled=\"@(saving || ResumenBloqueado || planningSyncLocked || impersonationReadOnly)\"", markup);
        Assert.Single(Regex.Matches(markup, "class=\"pdrawer-summary\"").Cast<Match>());
        Assert.DoesNotContain("Capacidad de fraccionamiento", markup);
        Assert.DoesNotContain("Usar todo el saldo", markup);
        Assert.DoesNotContain("días seleccionados", markup);
        Assert.DoesNotContain("SetQuickDaysAsync(7)", markup);
        Assert.DoesNotContain("SetQuickDaysAsync(8)", markup);
        Assert.DoesNotContain("SetQuickDaysAsync(15)", markup);
        Assert.DoesNotContain("SelectAlternative", markup);
        Assert.Contains("matchingIndex ?? (simulation.Alternatives.Count == 1 ? 0 : null)", markup);
        Assert.Contains("PuedeDividir && !QuickPlanningMode", markup);
        Assert.Contains("private PeriodoVacacionalVm? PlanningPeriod => SelectedPeriod ?? DefaultPlanningPeriod;", markup);
    }

    private static string FindRepositoryRoot()
    {
        var configuredRoot = Environment.GetEnvironmentVariable("IBR_REPOSITORY_ROOT");
        if (!string.IsNullOrWhiteSpace(configuredRoot)
            && File.Exists(Path.Combine(configuredRoot, "Ibr.Management.slnx")))
            return configuredRoot;

        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Ibr.Management.slnx"))) return directory.FullName;

        throw new DirectoryNotFoundException("No se encontró la raíz del repositorio desde el directorio de pruebas.");
    }
}

