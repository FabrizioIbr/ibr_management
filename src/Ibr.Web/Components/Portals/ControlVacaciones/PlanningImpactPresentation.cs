using Ibr.Application.Vacations.Planning;
using Ibr.Application.Vacations.Planning.Contratos;
using Ibr.Web.Components.Portals;

namespace Ibr.Web.Components.Portals.ControlVacaciones;

public enum VarianteImpacto
{
    Impacto,
    Alivio,
    Bloqueo
}

public sealed record ImpactoRangoVm(
    decimal DiasTomados,
    decimal DiasPorCubrir,
    decimal MinimoAntes,
    decimal MinimoDespues,
    string? MesSiguiente,
    string? Comparativo,
    VarianteImpacto Variante,
    decimal MinimoSugerido,
    string? BotonTexto,
    decimal PorCubrirHoy = 0m,
    int MesesRestantes = 0,
    string? Veredicto = null,
    string? ZonaEfectiva = null,
    decimal PisoEfectivo = 0m);

public static class PlanningImpactPresentation
{
    public static ImpactoRangoVm? Crear(
        MesPlanVm? month,
        ImpactoPlan? impacto,
        decimal? porCubrirHoy = null)
    {
        if (month is null || impacto is null || impacto.DiasBloque <= 0m)
        {
            return null;
        }

        var monthStart = new DateOnly(month.Year, month.Month, 1);
        var index = impacto.Meses
            .Select((item, position) => (item, position))
            .FirstOrDefault(pair => pair.item.Mes == monthStart)
            .position;
        var hasMonth = impacto.Meses.Any(item => item.Mes == monthStart);
        var nextMonth = hasMonth && index + 1 < impacto.Meses.Count
            ? impacto.Meses[index + 1]
            : null;
        var after = hasMonth ? impacto.Meses[index] : null;

        var antes = month.MinimoMesSiguiente;
        var despues = after?.MinimoMesSiguiente ?? antes;
        var nextLabel = nextMonth?.Mes.ToString("MMMM yyyy", new System.Globalization.CultureInfo("es-PE"));

        var minimo = after?.Piso ?? month.MinimoEsteMes;
        var effectiveZone = after is { Zona: not "Exigible" } ? after.Zona : month.Zona;
        var tomados = impacto.DiasBloque;
        var variante = effectiveZone == MotorRitmoForma.ModoObligatoria && tomados < minimo
            ? VarianteImpacto.Bloqueo
            : effectiveZone is MotorRitmoForma.ModoLibre or MotorRitmoForma.ModoUltimoMesLibre && tomados < minimo
                ? VarianteImpacto.Impacto
                : VarianteImpacto.Alivio;

        var veredicto = variante switch
        {
            VarianteImpacto.Bloqueo => "No permitido en este mes",
            VarianteImpacto.Alivio => "Cumples el mínimo",
            _ => "Quedas por debajo del ritmo"
        };

        var comparativo = nextLabel is null
            ? null
            : $"El mínimo de {nextLabel} pasa de {VacationUi.Days(antes)} a {VacationUi.Days(despues)}";

        return new ImpactoRangoVm(
            tomados,
            impacto.SPosterior,
            antes,
            despues,
            nextLabel,
            comparativo,
            variante,
            minimo,
            variante == VarianteImpacto.Bloqueo
                ? $"Usar {VacationUi.Days(minimo)} días"
                : null,
            porCubrirHoy ?? month.DiasPorCubrir,
            Math.Max(0, impacto.MPosterior),
            veredicto,
            effectiveZone,
            minimo);
    }
}
