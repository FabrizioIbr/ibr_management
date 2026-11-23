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
        if (!Validate(expression).IsValid) return [];

        CronExpression parsed;
        try
        {
            parsed = Parse(expression!.Trim());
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
            runs.Add(next.Value.LocalDateTime);
            reference = next.Value;
        }

        return runs;
    }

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
