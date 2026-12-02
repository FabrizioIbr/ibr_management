namespace Ibr.Domain.Entities;

/// <summary>Cabecera del KARDEX DE ACTIVOS TECN de Zoho (Sin_t_tulo3).</summary>
public class ZohoKardex
{
    public int ZohoKardexID { get; set; }
    public string ZohoRecordId { get; set; } = null!;
    public string? DocumentType { get; set; }
    public string DocumentNumber { get; set; } = null!;
    public int? EmployeeID { get; set; }

    public string? NombreCompleto { get; set; }
    public string? EstatusTrabajador { get; set; }
    public string? EstatusAtencion { get; set; }
    public string? EstatusGeneralTrabajador { get; set; }
    public string? ValidacionFinanzas { get; set; }
    public string? AsignadoEn { get; set; }
    public bool? AsignadoEnSede { get; set; }
    public bool? AsignadoEnDomicilio { get; set; }
    public string? Sede { get; set; }
    public string? Linea { get; set; }
    public string? Departamento { get; set; }
    public string? DetalleSolicitud { get; set; }
    public string? EstadoTI { get; set; }

    public DateOnly? FechaIngreso { get; set; }
    public DateOnly? FechaCese { get; set; }
    public DateOnly? FechaLiberacionLiquidacion { get; set; }
    public DateTime? FechaRecepcionDocumento { get; set; }
    public DateTime? FechaRegistro { get; set; }
    public DateTime? FechaNuevaSolicitud { get; set; }
    public string? Correlativo { get; set; }
    public string? SolicitudReferencia { get; set; }
    public decimal? ValorActivoSoles { get; set; }

    public DateTime? ZohoLastActivityTime { get; set; }
    public DateTime? UltimaConsultaZohoEl { get; set; }
    public bool? UltimaConsultaOk { get; set; }
    public string? HashOrigen { get; set; }

    public DateTime CreadoEl { get; set; }
    public DateTime? ActualizadoEl { get; set; }

    public Employee? Employee { get; set; }
    public ICollection<ZohoKardexDetalle> Detalles { get; set; } = new List<ZohoKardexDetalle>();
    public ICollection<ZohoKardexHistorial> Historial { get; set; } = new List<ZohoKardexHistorial>();
    public ICollection<TrasladoActivos> Traslados { get; set; } = new List<TrasladoActivos>();
    public ICollection<CesadoProcesoActivo> Evidencias { get; set; } = new List<CesadoProcesoActivo>();
}

/// <summary>Ítem del subformulario DETALLE_DE_EQUIPOS.</summary>
public class ZohoKardexDetalle
{
    public long ZohoKardexDetalleID { get; set; }
    public int ZohoKardexID { get; set; }
    public string ZohoDetalleRecordId { get; set; } = null!;
    public string TipoActivo { get; set; } = null!;
    public string? IdentificadorActivo { get; set; }
    public string? NumeroSerie { get; set; }
    public string EstatusActivo { get; set; } = null!;
    public DateOnly? FechaAsignacion { get; set; }
    public DateOnly? FechaDesasignacion { get; set; }
    public string? AsignacionEn { get; set; }
    public string? Observaciones { get; set; }
    public DateTime? CreatedTime { get; set; }
    public DateTime? ModifiedTime { get; set; }
    public string? HashOrigen { get; set; }
    public DateTime CreadoEl { get; set; }
    public DateTime? ActualizadoEl { get; set; }

    public ZohoKardex Kardex { get; set; } = null!;
    public ICollection<ZohoKardexHistorial> Historial { get; set; } = new List<ZohoKardexHistorial>();
    public ICollection<CesadoProcesoActivo> Evidencias { get; set; } = new List<CesadoProcesoActivo>();
}

/// <summary>Evento de cabecera o de un equipo del Kardex. <see cref="EventoClave"/> es determinista.</summary>
public class ZohoKardexHistorial
{
    public long ZohoKardexHistorialID { get; set; }
    public int ZohoKardexID { get; set; }
    public long? ZohoKardexDetalleID { get; set; }
    public string EventoClave { get; set; } = null!;
    public string TipoEvento { get; set; } = null!;
    public string? Campo { get; set; }
    public string? ValorAnterior { get; set; }
    public string? ValorNuevo { get; set; }
    public DateTime FechaEvento { get; set; }
    public string OrigenFecha { get; set; } = "Zoho";
    public string? MensajePublico { get; set; }
    public bool EsPublico { get; set; }
    public bool MensajeEditado { get; set; }
    public DateTime DetectadoEl { get; set; }

    public ZohoKardex Kardex { get; set; } = null!;
    public ZohoKardexDetalle? Detalle { get; set; }
}

public static class ZohoKardexEstado
{
    public const string Asignado = "ASIGNADO";
    public const string AsignadoTemporal = "ASIGNADO TEMPORAL";
    public const string Desasignado = "DESASIGNADO";
    public const string DesasignadoTemporal = "DESASIGNADO TEMPORAL";
    public const string Baja = "BAJA";
    public const string Cambio = "CAMBIO";
    public const string Desconocido = "DESCONOCIDO";

    public static readonly IReadOnlyList<string> All =
        [Asignado, AsignadoTemporal, Desasignado, DesasignadoTemporal, Baja, Cambio, Desconocido];
}
