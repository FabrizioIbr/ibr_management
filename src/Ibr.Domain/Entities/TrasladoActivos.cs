namespace Ibr.Domain.Entities;

/// <summary>Solicitud de traslado/asignación/desasignación importada de Zoho (SOLICITUD_FINANZAS).</summary>
public class TrasladoActivos
{
    public int TrasladoID { get; set; }
    public string ZohoRecordId { get; set; } = null!;

    public string? Ticket { get; set; }
    public string? NroSolicitud { get; set; }
    public string? Correlativo { get; set; }
    public string? TipoSolicitud { get; set; }
    public string? DetalleSolicitud { get; set; }
    public DateTime? FechaHoraSolicitud { get; set; }
    public DateOnly? FechaEstimadaAtencion { get; set; }

    public string? SolicitanteNombre { get; set; }
    public string? SolicitanteCorreo { get; set; }
    public string? TipoDocumento { get; set; }
    public string? NumeroDocumento { get; set; }
    public string? NombreCompleto { get; set; }
    public string? Campania { get; set; }
    public string? UnidadNegocio { get; set; }
    public string? Telefono { get; set; }
    public string? ContactoEmergencia { get; set; }
    public string? Distrito { get; set; }
    public string? Direccion { get; set; }
    public string? Referencias { get; set; }

    public string EstadoGeneral { get; set; } = null!;
    public DateTime? EstadoFecha { get; set; }
    public DateTime? ZohoModifiedTime { get; set; }

    public int? CesadoID { get; set; }
    public DateTime CreadoEl { get; set; }
    public DateTime? ActualizadoEl { get; set; }
    public DateTime? UltimaConsultaZohoEl { get; set; }
    public bool? UltimaConsultaOk { get; set; }

    // Campos descubiertos en SOLICITUD_FINANZAS.
    public string? SubtipoSolicitud { get; set; }
    public string? TipoSolicitudSede { get; set; }
    public string? EstadoRevision { get; set; }
    public string? EstadoTI { get; set; }
    public string? ConfirmacionTI { get; set; }
    public string? CasoResuelto { get; set; }
    public string? MotivoCambio { get; set; }
    public string? MotivoDesestimiento { get; set; }
    public string? SedeAsignacion { get; set; }
    public string? ParaSerAsignadoEn { get; set; }
    public string? CondicionActivo { get; set; }
    public string? EquipoAEntregarORecoger { get; set; }
    public string? OrigenTraslado { get; set; }
    public string? DestinoTraslado { get; set; }
    public string? BienATrasladar { get; set; }
    public int? Cantidad { get; set; }

    public string? ZohoKardexRecordId { get; set; }
    public int? ZohoKardexID { get; set; }
    public string? ZohoNumeroSolicitudRecordId { get; set; }
    public string? ZohoControlActivoRecordId { get; set; }

    public DateTime? FechaHoraAtencion { get; set; }
    public DateTime? FechaHoraDesestimiento { get; set; }
    public DateTime? FechaRechazo { get; set; }
    public DateTime? FechaCargosATI { get; set; }
    public DateTime? FechaCargosAFinanzas { get; set; }
    public DateOnly? FechaLiberacionFinanzas { get; set; }
    public DateOnly? FechaCese { get; set; }
    public DateOnly? FechaIngreso { get; set; }
    public DateOnly? FechaReporteRemuneraciones { get; set; }
    public DateOnly? FechaEnvioMacroRemuneraciones { get; set; }
    public DateOnly? FechaPagoLiquidacion { get; set; }
    public DateTime? FechaVerificacionInventario { get; set; }
    public DateTime? FechaInicialVerificacionKardex { get; set; }
    public bool? VerificacionInicialKardex { get; set; }
    public bool? VerificacionInventario { get; set; }
    public bool? CoordinacionColaborador { get; set; }

    public DateTime? ZohoLastActivityTime { get; set; }
    public string? HashOrigen { get; set; }

    public CesadoProceso? Cesado { get; set; }
    public ZohoKardex? ZohoKardex { get; set; }
    public ICollection<TrasladoActivosHistorial> Historial { get; set; } = new List<TrasladoActivosHistorial>();
    public ICollection<CesadoProcesoActivo> Evidencias { get; set; } = new List<CesadoProcesoActivo>();
}

/// <summary>Historial de estados de una solicitud. El índice único (TrasladoID, Estado, FechaEstado) evita duplicados.</summary>
public class TrasladoActivosHistorial
{
    public long HistorialID { get; set; }
    public int TrasladoID { get; set; }
    public string Estado { get; set; } = null!;
    public DateTime FechaEstado { get; set; }
    public string OrigenFecha { get; set; } = null!;
    public string? MensajePublico { get; set; }
    public bool EsPublico { get; set; } = true;
    public bool MensajeEditado { get; set; }
    public DateTime DetectadoEl { get; set; }

    public TrasladoActivos Traslado { get; set; } = null!;
}
