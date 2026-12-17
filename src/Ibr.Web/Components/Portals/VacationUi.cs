using System.Globalization;
using System.Text.RegularExpressions;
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
        "requested" or "pending" => ("warning", "Pendiente"),
        "signature_required" => ("info", "Falta firma"),
        "rejected" or "rechazado" => ("danger", "Rechazada"),
        "cancelled" or "canceled" or "cancelado" or "anulado" => ("neutral", "Anulada"),
        "aprobado" => ("success", "Aprobada"),
        "preaprobado" => ("warning", "Preaprobada"),
        "solicitada" => ("info", "Solicitada"),
        null or "" => ("neutral", "—"),
        _ => ("neutral", status)
    };

    public static (string BadgeClass, string Label) FunctionalPeriodStatus(string? status) => status switch
    {
        "Vigente" => ("success", "Vigente"),
        "Vencido" => ("danger", "Vencido"),
        "Consumido" => ("neutral", "Consumido"),
        "En formación" => ("info", "En formación"),
        "En revisión" => ("warning", "En revisión"),
        _ => ("neutral", status ?? "—")
    };

    /// <summary>Formato visual vigente: redondeo matemático a máximo dos decimales, sin truncar.</summary>
    public static string Days(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Days(decimal? value) => value is { } days ? Days(days) : "—";

    /// <summary>Valor técnico con precisión contable de hasta cuatro decimales para diagnóstico.</summary>
    public static string ExactDays(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    public static string ExactDaysTitle(decimal value) => $"Valor exacto: {ExactDays(value)} días";

    public static string? ExactDaysTitle(decimal? value) => value is { } days ? ExactDaysTitle(days) : null;

    public static string Date(DateOnly? value) => value?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "—";

    public static string MovementType(string? type) => type?.Trim() switch
    {
        "Goce" or "Tomadas" => "Vacaciones utilizadas",
        "Devengo" or "Ganadas" => "Derecho adquirido",
        "Compensacion" or "Compensadas" => "Compensación de vacaciones",
        "Vencimiento" or "Vencidas" => "Vencimiento de saldo",
        "Traspaso" => "Traspaso entre períodos",
        "Ajuste" => "Ajuste de saldo",
        "Trunca" or "Truncas" => "Derecho adquirido · días truncos",
        null or "" => "Movimiento vacacional",
        _ => "Regularización vacacional",
    };

    public static string MovementCategory(string? bag) => bag?.Trim().ToLowerInvariant() switch
    {
        "legales" => "Días legales",
        "legales_vencidas" => "Días vencidos",
        "legales_acumuladas" => "Días protegidos por convenio",
        "suspense" => "Saldo pendiente de clasificación",
        "trunca" or "truncas" => "Vacaciones truncas",
        "compra" => "Vacaciones compradas",
        null or "" => "Sin categoría asignada",
        _ => "Otra categoría vacacional",
    };

    public static string MovementReferenceType(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        "solicitud" => "Solicitud de vacaciones",
        "convenio" => "Convenio de acumulación",
        "compra" => "Compra de vacaciones",
        "traspaso" => "Traspaso de saldo",
        "vencimiento" => "Vencimiento de saldo",
        "cierre" => "Cierre de período",
        "manual" => "Registro manual",
        null or "" => "Sin referencia asociada",
        _ => "Referencia vacacional",
    };

    public static string MovementReference(string? type, int? id) => id is { } value
        ? $"{MovementReferenceType(type)} · {value}"
        : MovementReferenceType(type);

    public static string MovementOrigin(string? sourceSystem, string? sourceRecordKey, string? referenceType)
    {
        if (sourceRecordKey is not null)
        {
            var key = sourceRecordKey.Trim();
            if (key.Equals("Opening:Derechos", StringComparison.OrdinalIgnoreCase)) return "Reconocimiento inicial de derechos";
            if (key.Equals("Opening:GoceMacro", StringComparison.OrdinalIgnoreCase)
                || key.Equals("Opening:Goce", StringComparison.OrdinalIgnoreCase)) return "Registro inicial de vacaciones utilizadas";
            if (key.Equals("Opening:GoceSolicitud", StringComparison.OrdinalIgnoreCase)) return "Solicitud reconocida en la reconstrucción inicial";
            if (key.Equals("Opening:Truncas", StringComparison.OrdinalIgnoreCase)) return "Reconocimiento inicial de vacaciones truncas";
            if (key.Equals("Opening:Compensaciones", StringComparison.OrdinalIgnoreCase)) return "Reconocimiento inicial de compensaciones";
            if (key.Equals("Opening:Suspense", StringComparison.OrdinalIgnoreCase)) return "Saldo pendiente de clasificación";
            if (key.Equals("Opening:Neto", StringComparison.OrdinalIgnoreCase)) return "Saldo inicial consolidado";
            if (key.StartsWith("C4Evidence:", StringComparison.OrdinalIgnoreCase)) return "Evidencia de reconstrucción histórica";
            if (key.StartsWith("Regularizacion:CompraSuspense:", StringComparison.OrdinalIgnoreCase)) return "Clasificación de compra de vacaciones";
            if (key.StartsWith("Regularizacion:Suspense:", StringComparison.OrdinalIgnoreCase)) return "Clasificación de saldo vacacional";
            if (key.StartsWith("Regularizacion:ReversoGoce", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("Regularizacion:GoceReasignado", StringComparison.OrdinalIgnoreCase)) return "Corrección de vacaciones utilizadas";
            if (key.StartsWith("Regularizacion:", StringComparison.OrdinalIgnoreCase)) return "Regularización vacacional";
            if (key.StartsWith("Opening:", StringComparison.OrdinalIgnoreCase)) return "Reconstrucción inicial del saldo vacacional";
        }

        var reference = MovementReferenceType(referenceType);
        if (reference != "Sin referencia asociada" && reference != "Referencia vacacional") return reference;

        return sourceSystem?.Trim().ToUpperInvariant() switch
        {
            "BUK" => "Buk",
            "OPENING" => "Reconstrucción histórica",
            "HISTORICO" or "HISTÓRICO" => "Registro histórico",
            "IBR" => "Registro de Remuneraciones",
            "RECONCILIACION" or "RECONCILIACIÓN" => "Conciliación vacacional",
            null or "" => "Origen no especificado",
            _ => "Registro vacacional",
        };
    }

    public static string MovementEvidenceConfidence(string? confidence) => confidence?.Trim().ToLowerInvariant() switch
    {
        "alta" => "Alta",
        "media" => "Media",
        "baja" => "Baja",
        "revisión humana" => "Revisión humana",
        null or "" or "no informada" => "Sin evaluación registrada",
        _ => "Otra clasificación registrada",
    };

    public static string MovementReviewState(string? state) => state?.Trim().ToLowerInvariant() switch
    {
        "aprobado" => "Revisada",
        "revision" or "revisión" => "Pendiente de revisión",
        null or "" => "Sin revisión registrada",
        _ => "Estado de revisión registrado",
    };

    public static string FunctionalText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text ?? string.Empty;

        var result = text;
        var translations = new (string Technical, string Functional)[]
        {
            ("C4Evidence:Neto", "Evidencia de reconstrucción histórica"),
            ("C4Evidence:", "Evidencia de reconstrucción histórica"),
            ("representaciones C4", "registros de evidencia histórica"),
            ("evidencia C4", "evidencia histórica"),
            ("C4", "evidencia histórica"),
            ("Opening:Derechos", "reconocimiento inicial de derechos"),
            ("Opening:GoceMacro", "registro inicial de vacaciones utilizadas"),
            ("Opening:GoceSolicitud", "solicitud reconocida en la reconstrucción inicial"),
            ("Opening:Compensaciones", "reconocimiento inicial de compensaciones"),
            ("Opening:Suspense", "saldo pendiente de clasificación"),
            ("Opening:Truncas", "reconocimiento inicial de vacaciones truncas"),
            ("Opening:Neto", "saldo inicial consolidado"),
            ("Opening:", "reconstrucción inicial: "),
            ("Confianza no informada", "Sin evaluación registrada"),
            ("Ledger V2", "saldo vacacional oficial"),
            ("LedgerFinal", "histórico vacacional"),
            ("Ledger", "histórico vacacional"),
            ("Suspense", "saldo pendiente de clasificación"),
            ("Confianza", "calidad de evidencia"),
        };

        foreach (var (technical, functional) in translations)
            result = result.Replace(technical, functional, StringComparison.OrdinalIgnoreCase);

        result = Regex.Replace(result, @"\bBUK:\d+:\d{4}-\d{2}-\d{2}\b", "vínculo laboral registrado", RegexOptions.IgnoreCase);
        result = Regex.Replace(result, @"\bVacaciones_[A-Za-z0-9_]+\b", "registro vacacional", RegexOptions.IgnoreCase);
        return result;
    }
}
