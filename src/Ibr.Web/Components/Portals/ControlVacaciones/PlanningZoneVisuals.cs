namespace Ibr.Web.Components.Portals.ControlVacaciones;

public sealed record PlanningZoneVisual(
    string Zone,
    string Label,
    string Icon,
    string CssClass,
    string TextColor,
    string Background,
    string Tooltip,
    string ManualDescription);

public static class PlanningZoneVisuals
{
    public static readonly IReadOnlyList<PlanningZoneVisual> All =
    [
        new(
            "Libre",
            "Planificación libre",
            "calendar_today",
            "free",
            "#475569",
            "#F1F5F9",
            "Puedes planificar menos. Los días recomendados son una guía.",
            "Puedes elegir cuántos días tomar."),
        new(
            "UltimoMesLibre",
            "Último mes flexible",
            "schedule",
            "flex",
            "#A16207",
            "#FFFBEB",
            "Puedes planificar menos este mes; el siguiente podría volver a ser flexible o pasar a mínimo obligatorio según el saldo restante.",
            "Puedes tomar menos este mes; el siguiente tendrá mínimo."),
        new(
            "Obligatoria",
            "Mínimo obligatorio",
            "event",
            "required",
            "#2563EB",
            "#EFF6FF",
            "Debes cubrir el mínimo indicado para guardar.",
            "Debes cubrir el mínimo para guardar."),
        new(
            "Reduccion",
            "Reducción de saldo",
            "trending_down",
            "reduce",
            "#C2410C",
            "#FFF7ED",
            "Puedes planificar menos; el saldo restante se reduce.",
            "Puedes tomar menos; el saldo restante se reduce."),
        new(
            "Inviable",
            "Capacidad insuficiente",
            "warning_amber",
            "danger",
            "#DC2626",
            "#FEF2F2",
            "La capacidad del mes no cubre el saldo.",
            "El mes no cubre todo el saldo."),
        new(
            "Cubierto",
            "Objetivo cubierto",
            "check_circle",
            "ok",
            "#16A34A",
            "#F0FDF4",
            "No hay un mínimo pendiente.",
            "No tienes un mínimo pendiente.")
    ];

    public static PlanningZoneVisual? For(string? zone) =>
        All.FirstOrDefault(visual => string.Equals(visual.Zone, zone, StringComparison.Ordinal));
}
