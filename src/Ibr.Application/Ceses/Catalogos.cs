using Ibr.Domain.Entities;

namespace Ibr.Application.Ceses;

/// <summary>
/// Catálogo centralizado de estados de solicitud de Zoho y de sus mensajes públicos.
/// Los estados desconocidos se muestran con una representación neutra: no se inventa su significado.
/// </summary>
public static class SolicitudEstadoCatalogo
{
    public const string Pendiente = "PENDIENTE";
    public const string EnProceso = "EN PROCESO";
    public const string SolicitudDeCargo = "SOLICITUD DE CARGO";
    public const string EnTraslado = "EN TRASLADO";
    public const string Atendido = "ATENDIDO";
    public const string EntregadoCargoATI = "ENTREGADO CARGO A TI";
    public const string RevisadoPorTI = "REVISADO POR TI";
    public const string EntregadoCargoAFinanzas = "ENTREGADO CARGO A FINANZAS";
    public const string CargoRegistrado = "CARGO REGISTRADO";
    public const string Rechazado = "RECHAZADO";
    public const string Desistido = "DESISTIDO";
    public const string AtendidoInconcluso = "ATENDIDO INCONCLUSO";
    public const string SinContabilizar = "SIN CONTABILIZAR";

    private static readonly Dictionary<string, string> PublicMessages = new(StringComparer.OrdinalIgnoreCase)
    {
        [Pendiente] = "Hemos registrado tu solicitud de devolución de activos.",
        [EnProceso] = "Estamos gestionando tu solicitud.",
        [SolicitudDeCargo] = "Hemos asignado personal para recoger tus equipos.",
        [EnTraslado] = "Tus equipos fueron recogidos y se encuentran en traslado.",
        [Atendido] = "Nuestro personal administrativo ha recibido tus equipos para su revisión.",
        [EntregadoCargoATI] = "El área de TI está evaluando el estado de tus equipos.",
        [RevisadoPorTI] = "La evaluación técnica de tus equipos ha finalizado.",
        [EntregadoCargoAFinanzas] = "Finanzas está evaluando las observaciones técnicas y los posibles descuentos correspondientes.",
        [CargoRegistrado] = "La gestión administrativa de tus equipos ha finalizado.",
    };

    private static readonly HashSet<string> Exceptional = new(StringComparer.OrdinalIgnoreCase)
    {
        Rechazado, Desistido, AtendidoInconcluso
    };

    private static readonly HashSet<string> ResolvedExceptions = new(StringComparer.OrdinalIgnoreCase)
    {
        Rechazado, Desistido
    };

    public static IReadOnlyList<string> All { get; } =
        [Pendiente, EnProceso, SolicitudDeCargo, EnTraslado, Atendido, EntregadoCargoATI,
         RevisadoPorTI, EntregadoCargoAFinanzas, CargoRegistrado, Rechazado, Desistido,
         AtendidoInconcluso, SinContabilizar];

    public static IReadOnlyList<string> Excepcionales => Exceptional.ToList();

    public static string Normalize(string? value) => value?.Trim().ToUpperInvariant() ?? string.Empty;

    public static bool Es(string? value, string expected) =>
        string.Equals(Normalize(value), expected, StringComparison.OrdinalIgnoreCase);

    public static bool EsExcepcional(string? value) => Exceptional.Contains(Normalize(value));

    /// <summary>Solicitud rechazada/desistida: no exige llegar a CARGO REGISTRADO.</summary>
    public static bool EsExcepcionResuelta(string? value) => ResolvedExceptions.Contains(Normalize(value));

    public static bool EsFinal(string? value) =>
        Es(value, CargoRegistrado) || EsExcepcionResuelta(value);

    /// <summary>SIN CONTABILIZAR es provisionalmente huérfana/no relevante para el flujo automático.</summary>
    public static bool EsHuerfana(string? value) => Es(value, SinContabilizar);

    public static bool EsRelevante(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !Es(value, SinContabilizar) && !Es(value, "-None-");

    public static string MensajePublico(string? value)
    {
        var normalized = Normalize(value);
        if (PublicMessages.TryGetValue(normalized, out var message)) return message;
        if (EsExcepcional(normalized))
        {
            return "Tu solicitud requiere una revisión adicional. El área administrativa te contactará.";
        }

        return "Estamos revisando tu solicitud.";
    }
}

/// <summary>Tipos de evento de los historiales de ceses/Kardex.</summary>
public static class TipoEventoCatalogo
{
    public const string Creacion = "Creacion";
    public const string Actualizacion = "Actualizacion";
    public const string CambioEstado = "CambioEstado";
    public const string VerificacionBUK = "VerificacionBUK";
    public const string VerificacionActivos = "VerificacionActivos";
    public const string Asociacion = "Asociacion";
    public const string Reasignacion = "Reasignacion";
    public const string Devolucion = "Devolucion";
    public const string Liberacion = "Liberacion";
    public const string Reingreso = "Reingreso";
    public const string Pago = "Pago";
    public const string Desactivacion = "Desactivacion";
    public const string Importacion = "Importacion";
    public const string Discrepancia = "Discrepancia";
    public const string Alta = "Alta";
    public const string Baja = "Baja";
}

/// <summary>Orígenes de evidencia admitidos por el modelo.</summary>
public static class OrigenEvidenciaCatalogo
{
    public const string Kardex = CesadoProcesoActivoOrigen.Kardex;
    public const string Solicitud = CesadoProcesoActivoOrigen.Solicitud;
    public const string Manual = CesadoProcesoActivoOrigen.Manual;
    public const string Excel = CesadoProcesoActivoOrigen.Excel;
}
