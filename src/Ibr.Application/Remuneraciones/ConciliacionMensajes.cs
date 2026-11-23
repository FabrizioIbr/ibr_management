using System.Globalization;

namespace Ibr.Application.Remuneraciones;

/// <summary>
/// Traduce una línea de conciliación a lenguaje de negocio para el equipo de Remuneraciones.
/// El mensaje siempre explica el dato, la diferencia y la acción concreta a seguir.
/// </summary>
public static class ConciliacionMensajes
{
    private static readonly CultureInfo Peru = CultureInfo.GetCultureInfo("es-PE");

    public static string Detalle(
        string? concepto,
        string? periodo,
        decimal? valorC4,
        decimal? valorApi,
        decimal? valorLocal,
        decimal? delta)
    {
        var period = string.IsNullOrWhiteSpace(periodo) || string.Equals(periodo, "TOTAL", StringComparison.OrdinalIgnoreCase)
            ? "el periodo"
            : $"el periodo {periodo}";

        var c4 = valorC4 ?? 0m;
        var api = valorApi ?? 0m;
        var local = valorLocal ?? 0m;
        var difference = Math.Abs(delta ?? (c4 - api));

        return concepto?.Trim().ToLowerInvariant() switch
        {
            "compras" => Compras(period, c4, api, local, difference),
            "acumulaciones" => Acumulaciones(period, c4, api, local, difference),
            "legales" => Legales(period, c4, api, difference),
            "vencidas" => Vencidas(period, c4, api, difference),
            "solicitudes" => Solicitudes(c4, api, difference),
            _ => $"Hay una diferencia de {D(difference)} día(s) entre el Historial Corregido y Buk para {period}. Acción requerida: Revisar la información en Buk."
        };
    }

    private static string Compras(string period, decimal c4, decimal api, decimal local, decimal difference)
    {
        if (local > api)
        {
            var missing = local - api;
            return $"Remuneraciones registró una compra de {D(local)} días para {period}. " +
                   $"Buk solo refleja {D(api)}. Faltan {D(missing)} días por actualizar en Buk. " +
                   "Acción requerida: Actualizar la compra en Buk para que coincida con el registro local.";
        }

        if (api > local)
        {
            var extra = api - local;
            return $"Buk refleja {D(api)} día(s) compensado(s), pero Remuneraciones solo registró una compra de {D(local)} días para {period}. " +
                   $"Hay {D(extra)} día(s) de más en Buk. " +
                   "Acción requerida: Revisar si la compra local está incompleta o si Buk compensó días de más.";
        }

        if (c4 != local)
        {
            return $"La compra local y Buk coinciden en {D(local)} días para {period}, pero el Historial Corregido tiene {D(c4)} día(s) compensado(s). " +
                   "Acción requerida: Revisar si el historial necesita actualización.";
        }

        return $"La compra de {D(local)} días para {period} está conciliada con Buk y con el Historial Corregido.";
    }

    private static string Acumulaciones(string period, decimal c4, decimal api, decimal local, decimal difference)
    {
        var gap = Math.Abs(local - c4);
        var comparison = local >= c4
            ? $"Se registró un convenio de acumulación de {D(local)} días, pero el Excel original decía {D(c4)}. " +
              $"Hay una diferencia de {D(gap)} días."
            : $"El Excel original decía {D(c4)} días vencidos, pero el convenio de acumulación local solo tiene {D(local)} días. " +
              $"Hay una diferencia de {D(gap)} días.";

        return $"{comparison} " +
               "Acción requerida: Verificar si el Excel está desactualizado o si el convenio local se registró con días incorrectos.";
    }

    private static string Legales(string period, decimal c4, decimal api, decimal difference) =>
        $"Diferencia en días Ganados para {period}: El Historial tiene {D(c4)}, pero Buk reporta {D(api)}. " +
        "Acción requerida: Revisar la información en Buk.";

    private static string Vencidas(string period, decimal c4, decimal api, decimal difference) =>
        $"Diferencia en días Vencidos para {period}: El Historial tiene {D(c4)}, pero Buk reporta {D(api)}. " +
        "Acción requerida: Revisar la información en Buk.";

    private static string Solicitudes(decimal c4, decimal api, decimal difference) =>
        $"El total de solicitudes en Buk ({D(api)} días) no coincide con lo registrado en el Excel original ({D(c4)} días); " +
        $"hay {D(difference)} día(s) de diferencia. Acción requerida: Revisar si hay solicitudes aprobadas después del corte o si el historial necesita actualización.";

    private static string D(decimal value) => value.ToString("0.##", Peru);
}
