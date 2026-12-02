using Ibr.Application.Ceses;
using Ibr.Domain.Entities;

namespace Ibr.Application.External.Ceses;

/// <summary>Traducción pública de estados internos. No expone mensajes internos ni IDs técnicos.</summary>
public static class CeseSeguimientoPublicoCatalogo
{
    public const string Verificando = "Estamos verificando la información de tus equipos.";
    public const string ActivosPendientes = "Tienes equipos pendientes de devolución.";
    public const string EnDevolucion = "Estamos coordinando la devolución de tus equipos.";
    public const string SinActivos = "No tienes activos pendientes confirmados.";
    public const string Liberado = "Tu liberación administrativa ha sido registrada.";
    public const string PorRevisar = "Estamos revisando la información relacionada con tus equipos.";

    public static string EstadoActual(string? estado) => estado?.Trim().ToLowerInvariant() switch
    {
        "con activos" => ActivosPendientes,
        "en devolucion" => EnDevolucion,
        "sin activos confirmados" => SinActivos,
        "liberado" => Liberado,
        "discrepancia" => PorRevisar,
        _ => Verificando
    };

    public static string EstadoEquipo(string? estado) => estado?.Trim().ToLowerInvariant() switch
    {
        "asignado" => "Pendiente de devolución",
        "asignado temporal" => "Pendiente de devolución",
        "desasignado" => "Devuelto",
        "desasignado temporal" => "En revisión",
        _ => "Pendiente de verificación"
    };

    public static string EstadoLiberacion(bool tieneFecha, string? estado, bool sinActivosPendientes) =>
        tieneFecha || string.Equals(estado, CesadoProcesoEstado.Liberado, StringComparison.OrdinalIgnoreCase)
            ? "Liberación administrativa registrada"
            : sinActivosPendientes
                ? "No requiere liberación por activos"
                : "Pendiente de confirmación administrativa";

    public static string EstadoPago(DateOnly? fechaPago) =>
        fechaPago is null ? "Sin pago registrado" : "Pago registrado";

    public static string MensajeSolicitud(string? estado) => SolicitudEstadoCatalogo.MensajePublico(estado);

    /// <summary>Traduce el tipo técnico de Zoho a un título comprensible para el extrabajador.</summary>
    public static string TituloSolicitud(string? tipo, string? detalle)
    {
        var texto = $"{tipo} {detalle}".ToUpperInvariant();
        if (texto.Contains("CAMBIO", StringComparison.Ordinal)) return "Cambio de equipos";
        if (texto.Contains("DESASIGNACION", StringComparison.Ordinal) && texto.Contains("CESE", StringComparison.Ordinal))
            return "Devolución de equipos por cese";
        if (texto.Contains("DESASIGNACION", StringComparison.Ordinal) || texto.Contains("DEVOLUCION", StringComparison.Ordinal))
            return "Devolución de equipos";
        if (texto.Contains("ASIGNACION", StringComparison.Ordinal)) return "Asignación de equipos";
        return "Solicitud de activos";
    }
}
