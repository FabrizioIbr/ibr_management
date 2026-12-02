namespace Ibr.Domain.Entities;

/// <summary>
/// Evidencia de un activo dentro de un expediente. Guarda un snapshot del activo para no depender
/// del estado cambiante del Kardex. La clave lógica es <see cref="EvidenciaClave"/>, nunca el serial
/// ni el DNI.
/// </summary>
public class CesadoProcesoActivo
{
    public long CesadoProcesoActivoID { get; set; }
    public int CesadoProcesoID { get; set; }
    public int? ZohoKardexID { get; set; }
    public long? ZohoKardexDetalleID { get; set; }
    public int? TrasladoID { get; set; }

    public string EvidenciaClave { get; set; } = null!;

    public string TipoActivo { get; set; } = null!;
    public string? IdentificadorActivo { get; set; }
    public string? NumeroSerie { get; set; }
    public string EstadoActivo { get; set; } = null!;
    public DateOnly? FechaAsignacion { get; set; }
    public DateOnly? FechaDesasignacion { get; set; }

    public string OrigenEvidencia { get; set; } = null!;
    public string EstadoVerificacion { get; set; } = null!;
    public bool? RequiereDevolucion { get; set; }
    public string? ObservacionInterna { get; set; }
    public string? MensajePublico { get; set; }
    public bool EsPublico { get; set; }

    public DateTime CreadoEl { get; set; }
    public string? CreadoPor { get; set; }
    public DateTime? ActualizadoEl { get; set; }
    public string? ActualizadoPor { get; set; }

    public CesadoProceso CesadoProceso { get; set; } = null!;
    public ZohoKardex? ZohoKardex { get; set; }
    public ZohoKardexDetalle? ZohoKardexDetalle { get; set; }
    public TrasladoActivos? Traslado { get; set; }
}

public static class CesadoProcesoActivoOrigen
{
    public const string Kardex = "Kardex";
    public const string Solicitud = "Solicitud";
    public const string Manual = "Manual";
    public const string Excel = "Excel";

    public static readonly IReadOnlyList<string> All = [Kardex, Solicitud, Manual, Excel];
}
