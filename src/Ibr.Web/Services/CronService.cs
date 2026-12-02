using Cronos;
using Ibr.Application.Time;

namespace Ibr.Web.Services;

/// <summary>
/// Validación y vista previa de expresiones cron. Usa la misma librería (Cronos) y la misma
/// interpretación de zona (hora de Perú) que <see cref="IntegrationSchedulerService"/>, para que
/// lo que se ve en el formulario coincida con cuándo el planificador realmente ejecuta el endpoint.
/// </summary>
public static class CronService
{
    // min, hora, día del mes, mes, día de la semana. Rango de cada campo entero.
    private static readonly (string Label, int Min, int Max)[] Fields =
    [
        ("minuto", 0, 59),
        ("hora", 0, 23),
        ("día del mes", 1, 31),
        ("mes", 1, 12),
        ("día de la semana", 0, 7)
    ];

    public sealed record Preset(string Label, string Expression);

    /// <summary>Presets habituales que se ofrecen en el editor.</summary>
    public static IReadOnlyList<Preset> Presets { get; } =
    [
        new("Cada 5 minutos", "*/5 * * * *"),
        new("Cada 15 minutos", "*/15 * * * *"),
        new("Cada 30 minutos", "*/30 * * * *"),
        new("Cada hora", "0 * * * *"),
        new("Diario a medianoche", "0 0 * * *"),
        new("Diario a las 9:00", "0 9 * * *"),
        new("Días laborables a las 9:00", "0 9 * * 1-5"),
        new("Cada lunes a las 8:00", "0 8 * * 1"),
        new("Primer día del mes a medianoche", "0 0 1 * *")
    ];

    public sealed record Validation(bool IsValid, string? Error);

    /// <summary>Valida la expresión y devuelve un mensaje en español si es inválida. Vacío = válido (solo manual).</summary>
    public static Validation Validate(string? expression)
    {
        var trimmed = expression?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return new Validation(true, null);

        var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length is not (5 or 6))
        {
            return new Validation(false,
                "El cron debe tener 5 campos (minuto hora día mes día-semana)"
                + (tokens.Length == 6 ? "" : " o 6 con segundos") + ".");
        }

        var seconds = tokens.Length == 6;
        var checkedCount = seconds ? tokens.Length : Fields.Length;
        for (var index = 0; index < checkedCount; index++)
        {
            // Con 6 campos: el primero son segundos (0-59) y los demás se desplazan.
            (string Label, int Min, int Max) field = seconds && index == 0
                ? ("segundo", 0, 59)
                : Fields[seconds ? index - 1 : index];

            var error = CheckField(tokens[index], field.Label, field.Min, field.Max);
            if (error is not null) return new Validation(false, error);
        }

        try
        {
            Parse(trimmed);
        }
        catch (CronFormatException exception)
        {
            return new Validation(false, $"El cron no es válido: {exception.Message}.");
        }

        return new Validation(true, null);
    }

    /// <summary>Próximas ejecuciones (hora de Perú) para la expresión válida. Vacío o inválido = lista vacía.</summary>
    public static IReadOnlyList<DateTime> NextRuns(string? expression, int count = 5)
    {
        // Sin expresión no hay ocurrencias. Validate devuelve válido para null/vacío porque el
        // editor lo interpreta como "solo manual"; por eso se corta ANTES de Parse.
        var trimmed = expression?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return [];

        if (!Validate(trimmed).IsValid) return [];

        CronExpression parsed;
        try
        {
            parsed = Parse(trimmed);
        }
        catch (CronFormatException)
        {
            return [];
        }

        var runs = new List<DateTime>(count);
        // Se ancla en "ahora" de Perú y se encadenan las siguientes ocurrencias.
        var reference = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, PeruTime.Zone);
        for (var i = 0; i < count; i++)
        {
            var next = parsed.GetNextOccurrence(reference, PeruTime.Zone, inclusive: false);
            if (next is null) break;
            // La hora de pared se calcula SIEMPRE en America/Lima; .LocalDateTime usaría la zona
            // del servidor (en Azure normalmente UTC) y mostraba la vista previa 5 horas corrida.
            runs.Add(TimeZoneInfo.ConvertTime(next.Value, PeruTime.Zone).DateTime);
            reference = next.Value;
        }

        return runs;
    }

    /// <summary>Describe la programación en lenguaje natural. No promete intervalos exactos cuando el cron no lo es.</summary>
    public static string Describe(string? expression)
    {
        var trimmed = expression?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return "Sin programación";

        var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length != 5) return $"Cron personalizado: {trimmed}";

        var minute = tokens[0];
        var hour = tokens[1];
        var dayOfMonth = tokens[2];
        var month = tokens[3];
        var dayOfWeek = tokens[4];

        if (minute.StartsWith("*/", StringComparison.Ordinal)
            && int.TryParse(minute[2..], out var everyMinutes)
            && hour == "*" && dayOfMonth == "*" && month == "*" && dayOfWeek == "*")
        {
            return 60 % Math.Max(1, everyMinutes) == 0
                ? $"Cada {everyMinutes} minutos"
                : $"Cada {everyMinutes} minutos (se reinicia al inicio de cada hora)";
        }

        if (minute == "0"
            && hour.StartsWith("*/", StringComparison.Ordinal)
            && int.TryParse(hour[2..], out var everyHours)
            && dayOfMonth == "*" && month == "*" && dayOfWeek == "*")
        {
            return everyHours == 1
                ? "Cada hora (en punto)"
                : $"Cada {everyHours} horas (en punto)";
        }

        if (int.TryParse(minute, out var minuteValue) && month == "*")
        {
            if (hour.Contains(',') && dayOfMonth == "*" && dayOfWeek == "*")
            {
                return $"Diariamente a las {FormatHours(hour, minuteValue)}";
            }

            if (dayOfMonth == "*" && dayOfWeek == "*" && int.TryParse(hour, out var hourValue))
            {
                return $"Diariamente a las {hourValue:00}:{minuteValue:00}";
            }

            if (dayOfMonth == "*" && int.TryParse(hour, out hourValue))
            {
                return $"Semanalmente ({DayName(dayOfWeek)}) a las {hourValue:00}:{minuteValue:00}";
            }

            if (dayOfWeek == "*" && int.TryParse(dayOfMonth, out var monthDay) && int.TryParse(hour, out hourValue))
            {
                return $"Mensualmente el día {monthDay} a las {hourValue:00}:{minuteValue:00}";
            }
        }

        return $"Cron personalizado: {trimmed}";
    }

    private static string FormatHours(string hours, int minute) =>
        string.Join(", ", hours.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => int.TryParse(value, out var hour) ? $"{hour:00}:{minute:00}" : value));

    private static string DayName(string value) => value switch
    {
        "0" or "7" => "domingo",
        "1" => "lunes",
        "2" => "martes",
        "3" => "miércoles",
        "4" => "jueves",
        "5" => "viernes",
        "6" => "sábado",
        _ => value
    };

    // Mismo criterio que el planificador: 6 campos = con segundos, 5 = estándar.
    private static CronExpression Parse(string expression) =>
        CronExpression.Parse(expression,
            expression.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 5
                ? CronFormat.IncludeSeconds
                : CronFormat.Standard);

    // Revisa los enteros de un campo (suelta 'a', 'a-b', 'a,b,c', 'a/step', '*'). Los nombres
    // (SUN, JAN…) los deja pasar y los resuelve Cronos en Parse.
    private static string? CheckField(string token, string label, int min, int max)
    {
        if (token == "*") return null;

        foreach (var part in token.Split(','))
        {
            var body = part.Contains('/') ? part.Split('/')[0] : part;
            if (body == "*" || body.Length == 0) continue;
            if (body.Contains('-'))
            {
                var bounds = body.Split('-');
                if (bounds.Length != 2 || !int.TryParse(bounds[0], out var low) || !int.TryParse(bounds[1], out var high)) continue;
                if (low < min || low > max || high < min || high > max) return RangeMessage(label, min, max);
            }
            else if (int.TryParse(body, out var value))
            {
                if (value < min || value > max) return RangeMessage(label, min, max);
            }
        }

        return null;
    }

    private static string RangeMessage(string label, int min, int max) =>
        $"El campo de {label} debe estar entre {min} y {max}.";
}
