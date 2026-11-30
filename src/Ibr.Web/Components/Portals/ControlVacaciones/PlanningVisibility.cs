using System.Globalization;
using Ibr.Application.Vacations.Planning;
using Ibr.Web.Components.Portals;

namespace Ibr.Web.Components.Portals.ControlVacaciones;

public enum TipoVisibilidadMes
{
    Apagado,
    ConPlanes,
    Accion,
    Aviso,
    Vencimiento,
    Normal
}

public sealed record VisibilidadMesVm(
    TipoVisibilidadMes Tipo,
    string? Etiqueta = null,
    string? Icono = null,
    string? Tono = null,
    string? Aviso = null,
    string? Vencimiento = null,
    string? Mensaje = null)
{
    public bool MostrarEtiqueta => Tipo == TipoVisibilidadMes.Accion && !string.IsNullOrWhiteSpace(Etiqueta);
    public bool MostrarAviso => Tipo == TipoVisibilidadMes.Aviso && !string.IsNullOrWhiteSpace(Aviso);
    public bool MostrarVencimiento => Tipo == TipoVisibilidadMes.Vencimiento && !string.IsNullOrWhiteSpace(Vencimiento);
    public bool Habilitado => Tipo != TipoVisibilidadMes.Apagado;
}

public static class PlanningVisibility
{
    private static readonly CultureInfo EsPe = new("es-PE");

    public static IReadOnlyList<VisibilidadMesVm> Calcular(
        IReadOnlyList<MesPlanVm> months,
        Func<MesPlanVm, bool> tieneBloques)
    {
        var action = months
            .Where(month => month.Habilitado && EsMesDeAccion(month.Zona))
            .OrderBy(month => month.Year)
            .ThenBy(month => month.Month)
            .FirstOrDefault();

        return months.Select(month => Para(month, action, tieneBloques(month))).ToList();
    }

    public static VisibilidadMesVm Para(
        IReadOnlyList<MesPlanVm> months,
        MesPlanVm month,
        bool tieneBloques)
    {
        var action = months
            .Where(candidate => candidate.Habilitado && EsMesDeAccion(candidate.Zona))
            .OrderBy(candidate => candidate.Year)
            .ThenBy(candidate => candidate.Month)
            .FirstOrDefault();

        return Para(month, action, tieneBloques);
    }

    private static VisibilidadMesVm Para(
        MesPlanVm month,
        MesPlanVm? action,
        bool tieneBloques)
    {
        if (!month.Habilitado)
        {
            return new VisibilidadMesVm(TipoVisibilidadMes.Apagado);
        }

        if (month.RiskDate is { } vence
            && vence.Year == month.Year
            && vence.Month == month.Month)
        {
            var days = month.DiasPorCubrir > 0m ? month.DiasPorCubrir : month.RiskDays;
            return new VisibilidadMesVm(
                TipoVisibilidadMes.Vencimiento,
                Vencimiento: $"Vence {vence:dd/MM/yyyy} · {VacationUi.Days(days)} d");
        }

        if (action is not null && EsMesSiguiente(month, action))
        {
            return new VisibilidadMesVm(
                TipoVisibilidadMes.Aviso,
                Aviso: $"Desde {MonthLabel(month)}: mínimo {VacationUi.Days(month.MinimoEsteMes)} días");
        }

        if (tieneBloques)
        {
            return new VisibilidadMesVm(TipoVisibilidadMes.ConPlanes);
        }

        if (action is not null && EsMismoMes(month, action))
        {
            var (label, icon, tone, message) = Vocabulario(month.Zona, month.MinimoEsteMes);
            return new VisibilidadMesVm(TipoVisibilidadMes.Accion, label, icon, tone, Mensaje: message);
        }

        return new VisibilidadMesVm(TipoVisibilidadMes.Normal);
    }

    public static string? AnticipoBloqueo(IReadOnlyList<MesPlanVm> months, MesPlanVm? selected)
    {
        if (selected is null) return null;
        var first = months
            .Where(month => month.Habilitado
                            && month.Zona == MotorRitmoForma.ModoObligatoria
                            && month.MinimoEsteMes > 0m)
            .OrderBy(month => month.Year)
            .ThenBy(month => month.Month)
            .FirstOrDefault();

        return first is null
            ? null
            : $"Desde {MonthLabel(first)} no podrás guardar menos de {VacationUi.Days(first.MinimoEsteMes)} días";
    }
    public static string? Etiqueta(string? zona) => PlanningZoneVisuals.For(zona)?.Label;

    public static string? Icono(string? zona) => PlanningZoneVisuals.For(zona)?.Icon;

    public static string? Tono(string? zona) => PlanningZoneVisuals.For(zona)?.CssClass;
    public static string? Mensaje(string? zona, decimal minimo) => zona switch
    {
        MotorRitmoForma.ModoLibre =>
            "Puedes planificar menos. Los días recomendados son una guía.",
        MotorRitmoForma.ModoUltimoMesLibre =>
            "Puedes planificar menos este mes. El siguiente podría volver a ser flexible o pasar a mínimo obligatorio según el saldo restante.",
        MotorRitmoForma.ModoObligatoria =>
            $"Mínimo obligatorio: {VacationUi.Days(minimo)} días. Si planificas menos, no podrás guardar.",
        MotorRitmoForma.ModoReduccion =>
            "Puedes planificar menos. El saldo restante se reduce.",
        MotorRitmoForma.ModoInviable =>
            "La capacidad del mes no cubre el saldo. Planifica lo antes posible.",
        MotorRitmoForma.ModoCubierto =>
            "Objetivo cubierto. No hay un mínimo pendiente.",
        _ => null
    };

    private static (string? Label, string? Icon, string? Tone, string? Message) Vocabulario(string? zona, decimal minimo) =>
        (Etiqueta(zona), Icono(zona), Tono(zona), Mensaje(zona, minimo));

    private static bool EsMesDeAccion(string? zona) =>
        zona is MotorRitmoForma.ModoUltimoMesLibre
            or MotorRitmoForma.ModoObligatoria
            or MotorRitmoForma.ModoReduccion
            or MotorRitmoForma.ModoInviable;

    private static bool EsMismoMes(MesPlanVm left, MesPlanVm right) =>
        left.Year == right.Year && left.Month == right.Month;

    private static bool EsMesSiguiente(MesPlanVm month, MesPlanVm action) =>
        month.Year == action.Year && month.Month == action.Month + 1
        || month.Year == action.Year + 1 && action.Month == 12 && month.Month == 1;

    private static string MonthLabel(MesPlanVm month) =>
        new DateOnly(month.Year, month.Month, 1).ToString("MMMM yyyy", EsPe);
}
