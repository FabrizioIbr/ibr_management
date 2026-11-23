using System.Globalization;
using Ibr.Application.Vacations;

namespace Ibr.Web.Components.Portals;

/// <summary>Etiquetas y clases de presentación para el semáforo del portal de vacaciones.</summary>
public static class VacationUi
{
    public const string ColorNormal = "#16A34A";
    public const string ColorAlerta = "#EAB308";
    public const string ColorCritico = "#F97316";
    public const string ColorVencido = "#DC2626";

    public static (string Label, string BadgeClass) Risk(string level) => level switch
    {
        "vencido" => ("Vencido", "danger"),
        "critico" => ("Crítico", "orange"),
        "alerta" => ("Por Vencer", "warning"),
        _ => ("Normal", "success")
    };

    public const string ColorPrioridadCritica = ColorCritico;
    public const string ColorPrioridadAlta = ColorAlerta;
    public const string ColorRegularizacion = ColorVencido;

    /// <summary>
    /// Prioridad del colaborador → (etiqueta, clase de badge, color).
    /// Regularización = vencidos reales · Crítico = acumulados o vence en menos de 3 meses ·
    /// Alto = vence entre 3 y 6 meses · Normal = disponible con más de 6 meses o sin fecha.
    /// </summary>
    public static (string Label, string BadgeClass, string Color) Priority(string? priority)
    {
        var (badgeClass, color) = priority switch
        {
            "regularizacion" => ("danger", ColorRegularizacion),
            "critico" => ("orange", ColorPrioridadCritica),
            "alto" => ("warning", ColorPrioridadAlta),
            _ => ("success", ColorNormal)
        };

        return (VacationPriorityLabel.Of(priority), badgeClass, color);
    }

    /// <summary>Clasificación por días de un periodo FIFO: Disponible, Por Vencer o Vencido.</summary>
    public static (string Css, string Label) DayClassification(string? classification) => classification switch
    {
        "prioritaria" => ("info", "Prioritaria"),
        "vencido" => ("danger", "Vencido"),
        "por_vencer" => ("warning", "Por Vencer"),
        _ => ("success", "Disponible")
    };

    /// <summary>Bolsa del ledger maestro → etiqueta y clase de badge.</summary>
    public static (string Css, string Label) Bag(string? bag) => bag?.Trim().ToLowerInvariant() switch
    {
        "prioritaria" => ("info", "Prioritaria"),
        "trunca" => ("neutral", "Trunca"),
        "compra" => ("warning", "Compra"),
        _ => ("success", "Normal")
    };

    /// <summary>Tipo de fila de <c>Vacaciones_LedgerFinal</c> (C4) → etiqueta y clase de badge.</summary>
    public static (string Css, string Label) LedgerType(string? tipo) => tipo?.Trim().ToLowerInvariant() switch
    {
        "legales_vencidas" => ("danger", "Vencidas"),
        "legales_acumuladas" => ("orange", "Acumuladas"),
        _ => ("info", "Legales")
    };

    /// <summary>Estado interno de una solicitud de Buk → (clase de badge, etiqueta).</summary>
    public static (string BadgeClass, string Label) BukStatus(string? status) => status?.ToLowerInvariant() switch
    {
        "approved" => ("success", "Aprobada"),
        "pre_approved" => ("warning", "Preaprobada"),
        "submitted" => ("info", "Solicitada"),
        "signature_required" => ("info", "Falta firma"),
        "rejected" => ("danger", "Rechazada"),
        null or "" => ("neutral", "—"),
        _ => ("neutral", status)
    };

    public static string Days(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Date(DateOnly? value) => value?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "—";
}
