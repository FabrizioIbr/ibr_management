namespace Ibr.Application.Ceses;

public sealed class CesadoExpedienteResumenDto
{
    public int CesadoProcesoID { get; init; }
    public int EmployeeID { get; init; }
    public string? EmpleadoNombre { get; init; }
    public string? TipoDocumento { get; init; }
    public string? Documento { get; init; }
    public int? CompanyID { get; init; }
    public string? CompanyName { get; init; }
    public string? Periodo { get; init; }
    public DateOnly? FechaIngreso { get; init; }
    public DateOnly? FechaCese { get; init; }
    public string? MotivoCese { get; init; }
    public string? VinculoLaboralId { get; init; }
    public string EstadoGeneral { get; init; } = string.Empty;
    public string EstadoVerificacionBUK { get; init; } = string.Empty;
    public string EstadoVerificacionActivos { get; init; } = string.Empty;
    public bool TieneActivoEmpresa { get; init; }
    public bool? TieneActivoVerificado { get; init; }
    public bool? Liquidacion { get; init; }
    public decimal? NetoLbs { get; init; }
    public string? AdministracionPunto { get; init; }
    public DateOnly? FechaLiberacionAdmin { get; init; }
    public DateOnly? FechaEnvioListaFinanzas { get; init; }
    public bool MacrosEnviadasFinanzas { get; init; }
    public DateOnly? FechaEnvioMacrosFinanzas { get; init; }
    public bool TieneDescuentoEquipo { get; init; }
    public DateOnly? FechaPago { get; init; }
    public bool SeguimientoActivo { get; init; }
    public string Origen { get; init; } = string.Empty;
    public DateTime? ActualizadoEl { get; init; }
    public int ActivosTotal { get; init; }
    public int ActivosPendientes { get; init; }
    public int SolicitudesTotal { get; init; }
    public DateTime? FechaVerificacionActivos { get; init; }
    public byte[]? RowVersion { get; init; }
    public string? EmpleadoStatusActual { get; init; }
    public string? ObservacionVerificacion { get; init; }
}

public sealed class CesadoExpedienteDetalleDto
{
    public int CesadoProcesoID { get; init; }
    public int EmployeeID { get; init; }
    public string? EmpleadoNombre { get; init; }
    public string? TipoDocumento { get; init; }
    public string? Documento { get; init; }
    public int? CompanyID { get; init; }
    public string? CompanyName { get; init; }
    public string? Periodo { get; init; }
    public DateOnly? FechaIngreso { get; init; }
    public DateOnly? FechaCese { get; init; }
    public string? MotivoCese { get; init; }
    public string? VinculoLaboralId { get; init; }
    public string? ExpedienteClave { get; init; }
    public string Origen { get; init; } = string.Empty;
    public bool SeguimientoActivo { get; init; }

    public bool? Liquidacion { get; init; }
    public decimal? NetoLbs { get; init; }
    public bool TieneActivoEmpresa { get; init; }
    public bool? TieneActivoVerificado { get; init; }
    public bool TieneDescuentoEquipo { get; init; }
    public string? ComentariosRemuneraciones { get; init; }
    public DateOnly? FechaEnvioListaFinanzas { get; init; }
    public string? AdministracionPunto { get; init; }
    public DateOnly? FechaLiberacionAdmin { get; init; }
    public bool MacrosEnviadasFinanzas { get; init; }
    public DateOnly? FechaEnvioMacrosFinanzas { get; init; }
    public DateOnly? FechaPago { get; init; }
    public bool EnviadoPorPlataforma { get; init; }

    public string EstadoGeneral { get; init; } = string.Empty;
    public string EstadoVerificacionBUK { get; init; } = string.Empty;
    public string EstadoVerificacionActivos { get; init; } = string.Empty;
    public DateTime? FechaVerificacionBUK { get; init; }
    public DateTime? FechaVerificacionActivos { get; init; }
    public byte[]? RowVersion { get; init; }
    public string? VerificadoBUKPor { get; init; }
    public string? VerificadoActivosPor { get; init; }
    public string? ObservacionVerificacion { get; init; }
    public string? EmpleadoStatusActual { get; init; }
    public DateOnly? EmpleadoHireDateActual { get; init; }
    public DateOnly? EmpleadoFechaCeseActual { get; init; }

    public DateTime CreadoEl { get; init; }
    public string? CreadoPor { get; init; }
    public DateTime? ActualizadoEl { get; init; }
    public string? ActualizadoPor { get; init; }

    public IReadOnlyList<CesadoProcesoActivoDto> Activos { get; init; } = [];
    public IReadOnlyList<CesadoProcesoHistorialDto> Historial { get; init; } = [];
    public IReadOnlyList<TrasladoActivoDto> Solicitudes { get; init; } = [];
    public IReadOnlyList<ZohoKardexDto> Kardex { get; init; } = [];
}

public sealed class CesadoProcesoActivoDto
{
    public long CesadoProcesoActivoID { get; init; }
    public string TipoActivo { get; init; } = string.Empty;
    public string? IdentificadorActivo { get; init; }
    public string? NumeroSerie { get; init; }
    public string EstadoActivo { get; init; } = string.Empty;
    public DateOnly? FechaAsignacion { get; init; }
    public DateOnly? FechaDesasignacion { get; init; }
    public string OrigenEvidencia { get; init; } = string.Empty;
    public string EstadoVerificacion { get; init; } = string.Empty;
    public bool? RequiereDevolucion { get; init; }
    public string? ObservacionInterna { get; init; }
    public string? MensajePublico { get; init; }
    public bool EsPublico { get; init; }
}

public sealed class CesadoProcesoHistorialDto
{
    public long CesadoProcesoHistorialID { get; init; }
    public string TipoEvento { get; init; } = string.Empty;
    public string? Campo { get; init; }
    public string? ValorAnterior { get; init; }
    public string? ValorNuevo { get; init; }
    public string? EstadoAnterior { get; init; }
    public string? EstadoNuevo { get; init; }
    public string? Motivo { get; init; }
    public string Origen { get; init; } = string.Empty;
    public string? Usuario { get; init; }
    public DateTime FechaEvento { get; init; }
    public string? MensajePublico { get; init; }
    public bool EsPublico { get; init; }
}

public sealed class TrasladoActivoDto
{
    public int TrasladoID { get; init; }
    public string ZohoRecordId { get; init; } = string.Empty;
    public string? NroSolicitud { get; init; }
    public string? TipoSolicitud { get; init; }
    public string? DetalleSolicitud { get; init; }
    public string EstadoGeneral { get; init; } = string.Empty;
    public int? CesadoID { get; init; }
    public DateTime? FechaHoraSolicitud { get; init; }
    public DateTime? FechaHoraAtencion { get; init; }
    public DateTime? FechaCargosAFinanzas { get; init; }
    public string? EquipoAEntregarORecoger { get; init; }
    public string? ZohoKardexRecordId { get; init; }
    public string? MensajePublico { get; init; }
    public bool Relevante { get; init; }
    public bool Huerfana { get; init; }
    public DateTime? UltimaConsultaZohoEl { get; init; }
    public IReadOnlyList<TrasladoActivoHistorialDto> Historial { get; init; } = [];
}

public sealed class TrasladoActivoHistorialDto
{
    public long HistorialID { get; init; }
    public string Estado { get; init; } = string.Empty;
    public DateTime FechaEstado { get; init; }
    public string OrigenFecha { get; init; } = string.Empty;
    public string? MensajePublico { get; init; }
    public bool EsPublico { get; init; }
    public bool MensajeEditado { get; init; }
    public DateTime DetectadoEl { get; init; }
}

public sealed class ZohoKardexDto
{
    public string ZohoRecordId { get; init; } = string.Empty;
    public string DocumentNumber { get; init; } = string.Empty;
    public string? DocumentType { get; init; }
    public string? NombreCompleto { get; init; }
    public string? EstatusTrabajador { get; init; }
    public string? EstatusAtencion { get; init; }
    public string? EstatusGeneralTrabajador { get; init; }
    public string? ValidacionFinanzas { get; init; }
    public string? AsignadoEn { get; init; }
    public bool? AsignadoEnSede { get; init; }
    public bool? AsignadoEnDomicilio { get; init; }
    public string? Sede { get; init; }
    public string? Linea { get; init; }
    public string? Departamento { get; init; }
    public string? DetalleSolicitud { get; init; }
    public string? EstadoTI { get; init; }
    public DateOnly? FechaIngreso { get; init; }
    public DateOnly? FechaCese { get; init; }
    public DateOnly? FechaLiberacionLiquidacion { get; init; }
    public DateTime? FechaRecepcionDocumento { get; init; }
    public DateTime? FechaRegistro { get; init; }
    public DateTime? FechaNuevaSolicitud { get; init; }
    public string? Correlativo { get; init; }
    public string? SolicitudReferencia { get; init; }
    public decimal? ValorActivoSoles { get; init; }
    public DateTime? ZohoLastActivityTime { get; init; }
    public IReadOnlyList<ZohoKardexDetalleDto> Detalles { get; init; } = [];
}

public sealed class ZohoKardexDetalleDto
{
    public string ZohoDetalleRecordId { get; init; } = string.Empty;
    public string TipoActivo { get; init; } = string.Empty;
    public string? IdentificadorActivo { get; init; }
    public string? NumeroSerie { get; init; }
    public string EstatusActivo { get; init; } = string.Empty;
    public DateOnly? FechaAsignacion { get; init; }
    public DateOnly? FechaDesasignacion { get; init; }
    public string? AsignacionEn { get; init; }
    public string? Observaciones { get; init; }
    public DateTime? CreatedTime { get; init; }
    public DateTime? ModifiedTime { get; init; }
}

public sealed class TrasladoZohoDto
{
    public string ZohoRecordId { get; init; } = string.Empty;
    public string DocumentNumber { get; init; } = string.Empty;
    public string? DocumentType { get; init; }
    public string? NroSolicitud { get; init; }
    public string? TipoSolicitud { get; init; }
    public string? DetalleSolicitud { get; init; }
    public string? SubtipoSolicitud { get; init; }
    public string? TipoSolicitudSede { get; init; }
    public string? EstadoGeneral { get; init; }
    public string? EstadoRevision { get; init; }
    public string? EstadoTI { get; init; }
    public string? ConfirmacionTI { get; init; }
    public string? CasoResuelto { get; init; }
    public string? MotivoCambio { get; init; }
    public string? MotivoDesestimiento { get; init; }
    public string? SedeAsignacion { get; init; }
    public string? ParaSerAsignadoEn { get; init; }
    public string? CondicionActivo { get; init; }
    public string? EquipoAEntregarORecoger { get; init; }
    public string? OrigenTraslado { get; init; }
    public string? DestinoTraslado { get; init; }
    public string? BienATrasladar { get; init; }
    public int? Cantidad { get; init; }
    public string? ZohoKardexRecordId { get; init; }
    public string? ZohoNumeroSolicitudRecordId { get; init; }
    public string? ZohoControlActivoRecordId { get; init; }
    public DateTime? FechaHoraSolicitud { get; init; }
    public DateOnly? FechaEstimadaAtencion { get; init; }
    public DateTime? FechaHoraAtencion { get; init; }
    public DateTime? FechaHoraDesestimiento { get; init; }
    public DateTime? FechaRechazo { get; init; }
    public DateTime? FechaCargosATI { get; init; }
    public DateTime? FechaCargosAFinanzas { get; init; }
    public DateOnly? FechaLiberacionFinanzas { get; init; }
    public DateOnly? FechaCese { get; init; }
    public DateOnly? FechaIngreso { get; init; }
    public DateOnly? FechaReporteRemuneraciones { get; init; }
    public DateOnly? FechaEnvioMacroRemuneraciones { get; init; }
    public DateOnly? FechaPagoLiquidacion { get; init; }
    public DateTime? FechaVerificacionInventario { get; init; }
    public DateTime? FechaInicialVerificacionKardex { get; init; }
    public bool? VerificacionInicialKardex { get; init; }
    public bool? VerificacionInventario { get; init; }
    public bool? CoordinacionColaborador { get; init; }
    public DateTime? ZohoLastActivityTime { get; init; }
    public string? SolicitanteNombre { get; init; }
    public string? SolicitanteCorreo { get; init; }
    public string? NombreCompleto { get; init; }
    public string? Campania { get; init; }
    public string? UnidadNegocio { get; init; }
    public string? Telefono { get; init; }
    public string? ContactoEmergencia { get; init; }
    public string? Distrito { get; init; }
    public string? Direccion { get; init; }
    public string? Referencias { get; init; }
    public string? Ticket { get; init; }
    public string? Correlativo { get; init; }
}

public sealed class CrearCesadoRequest
{
    public int EmployeeID { get; init; }
    public int? CompanyID { get; init; }
    public DateOnly? FechaIngreso { get; init; }
    public DateOnly? FechaCese { get; init; }
    public string? MotivoCese { get; init; }
    public string? Periodo { get; init; }
    public bool? Liquidacion { get; init; }
    public decimal? NetoLbs { get; init; }
    public string? ComentariosRemuneraciones { get; init; }
    public bool TieneActivoEmpresa { get; init; }
    public bool TieneDescuentoEquipo { get; init; }
    public string? Actor { get; init; }
}

public sealed class ActualizarCesadoRequest
{
    public int? CompanyID { get; init; }
    public DateOnly? FechaIngreso { get; init; }
    public DateOnly? FechaCese { get; init; }
    public string? MotivoCese { get; init; }
    public string? Periodo { get; init; }
    public bool? Liquidacion { get; init; }
    public decimal? NetoLbs { get; init; }
    public string? ComentariosRemuneraciones { get; init; }
    public DateOnly? FechaEnvioListaFinanzas { get; init; }
    public string? AdministracionPunto { get; init; }
    public DateOnly? FechaLiberacionAdmin { get; init; }
    public bool? MacrosEnviadasFinanzas { get; init; }
    public DateOnly? FechaPago { get; init; }
    public bool? EnviadoPorPlataforma { get; init; }
    public bool? TieneActivoEmpresa { get; init; }
    public bool? TieneDescuentoEquipo { get; init; }
    public bool? TieneActivoVerificado { get; init; }
    public string? EstadoGeneral { get; init; }
    public string? ObservacionVerificacion { get; init; }
    public string? Actor { get; init; }
}

public sealed class DesactivarCesadoRequest
{
    public string Motivo { get; init; } = string.Empty;
    public string? Actor { get; init; }
}

public sealed class ConfirmarLiberacionRequest
{
    public DateOnly FechaConfirmacion { get; init; }
    public string? OrigenFecha { get; init; }
    public string? Actor { get; init; }
    public string? Observacion { get; init; }
}

public sealed class CesesAuditoriaQuery
{
    public int? CesadoProcesoID { get; init; }
    public string? Term { get; init; }
    public string? TipoDocumento { get; init; }
    public string? Documento { get; init; }
    public string? Periodo { get; init; }
    public DateTime? FechaDesde { get; init; }
    public DateTime? FechaHasta { get; init; }
    public string? Usuario { get; init; }
    public string? Categoria { get; init; }
    public string? Origen { get; init; }
    public bool IncludeFinancial { get; init; }
    public int? CompanyID { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? SortBy { get; init; }
    public bool SortDescending { get; init; } = true;
}

public sealed class CesesAuditoriaPageDto
{
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public IReadOnlyList<CesesAuditoriaItemDto> Items { get; init; } = [];
    public CesesAuditoriaIndicadoresDto Indicadores { get; init; } = new();
}

public sealed class CesesAuditoriaIndicadoresDto
{
    public int Movimientos { get; init; }
    public int Actualizaciones { get; init; }
    public int Verificaciones { get; init; }
}

public sealed class CesesAuditoriaItemDto
{
    public string Id { get; init; } = string.Empty;
    public int CesadoProcesoID { get; init; }
    public int EmployeeID { get; init; }
    public string? EmpleadoNombre { get; init; }
    public string? TipoDocumento { get; init; }
    public string? Documento { get; init; }
    public DateTime FechaEvento { get; init; }
    public string Categoria { get; init; } = string.Empty;
    public string Descripcion { get; init; } = string.Empty;
    public string? CampoEtiqueta { get; init; }
    public string? ValorAnterior { get; init; }
    public string? ValorNuevo { get; init; }
    public string? Usuario { get; init; }
    public string Origen { get; init; } = string.Empty;
    public string? Motivo { get; init; }
    public bool EsPublico { get; init; }
    public string Fuente { get; init; } = string.Empty;
}
public sealed class CesesDashboardQuery
{
    public string? Periodo { get; init; }
    public DateOnly? FechaCeseDesde { get; init; }
    public DateOnly? FechaCeseHasta { get; init; }
    public string? Origen { get; init; }
    public bool? SeguimientoActivo { get; init; }
    public bool IncludeFinancial { get; init; }
    public int? CompanyID { get; init; }
}

public sealed class CesesDashboardDto
{
    public CesesDashboardIndicadoresDto Indicadores { get; init; } = new();
    public IReadOnlyList<CesesDashboardSeriesItem> CesesPorMes { get; init; } = [];
    public IReadOnlyList<CesesDashboardSeriesItem> Estados { get; init; } = [];
    public IReadOnlyList<CesesDashboardSeriesItem> Activos { get; init; } = [];
    public IReadOnlyList<CesesDashboardSeriesItem> Financiero { get; init; } = [];
    public CesesDashboardAtencionDto Atencion { get; init; } = new();
    public bool IncluyeFinanzas { get; init; }
}

public sealed class CesesDashboardIndicadoresDto
{
    public int EnSeguimiento { get; init; }
    public int PendientesVerificacion { get; init; }
    public int ExtrabajadoresConActivos { get; init; }
    public int EquiposPendientes { get; init; }
    public int LiberacionesPendientes { get; init; }
    public int LiquidacionesSinPago { get; init; }
    public int PagosRegistrados { get; init; }
}

public sealed class CesesDashboardAtencionDto
{
    public int PendientesVerificacion { get; init; }
    public int Discrepancias { get; init; }
    public int ActivosPendientes { get; init; }
    public int LiberacionesPendientes { get; init; }
    public int LiquidacionesSinPago { get; init; }
}

public sealed class CesesDashboardSeriesItem
{
    public string Label { get; init; } = string.Empty;
    public int Total { get; init; }
}
public sealed class CesesConciliacionQuery
{
    public string? Term { get; init; }
    public string? TipoDocumento { get; init; }
    public string? Periodo { get; init; }
    public string? Origen { get; init; }
    public string? EstadoVerificacionBUK { get; init; }
    public string? EstadoVerificacionActivos { get; init; }
    public string? TipoDiscrepancia { get; init; }
    public string? EstadoConciliacion { get; init; }
    public bool? SeguimientoActivo { get; init; }
    public bool IncludeFinancial { get; init; }
    public int? CompanyID { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? SortBy { get; init; }
    public bool SortDescending { get; init; }
}

public sealed class CesesConciliacionPageDto
{
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public IReadOnlyList<CesesConciliacionItemDto> Items { get; init; } = [];
    public CesesConciliacionIndicadoresDto Indicadores { get; init; } = new();
}

public sealed class CesesConciliacionIndicadoresDto
{
    public int PendientesVerificar { get; init; }
    public int Discrepancias { get; init; }
    public int SinEvidencia { get; init; }
    public int Conciliados { get; init; }
}

public sealed class CesesConciliacionItemDto
{
    public int CesadoProcesoID { get; init; }
    public int EmployeeID { get; init; }
    public string? EmpleadoNombre { get; init; }
    public string? TipoDocumento { get; init; }
    public string? Documento { get; init; }
    public DateOnly? FechaCese { get; init; }
    public string? Periodo { get; init; }
    public string Origen { get; init; } = string.Empty;
    public bool TieneActivoEmpresa { get; init; }
    public bool? TieneActivoVerificado { get; init; }
    public string EstadoVerificacionBUK { get; init; } = string.Empty;
    public string EstadoVerificacionActivos { get; init; } = string.Empty;
    public string EstadoGeneral { get; init; } = string.Empty;
    public string? AdministracionPunto { get; init; }
    public DateOnly? FechaLiberacionAdmin { get; init; }
    public bool SeguimientoActivo { get; init; }
    public DateTime? FechaVerificacionActivos { get; init; }
    public int ActivosPendientes { get; init; }
    public int SolicitudesSinAsociar { get; init; }
    public string EstadoConciliacion { get; init; } = string.Empty;
    public IReadOnlyList<string> TiposDiscrepancia { get; init; } = [];
    public IReadOnlyList<string> Mensajes { get; init; } = [];
    public bool TieneDiscrepanciaConfirmada { get; init; }
    public bool TieneInformacionSuficiente { get; init; }
}
public sealed class ActualizarLiquidacionRequest
{
    public bool? Liquidacion { get; init; }
    public decimal? NetoLbs { get; init; }
    public bool? TieneDescuentoEquipo { get; init; }
    public string? ComentariosRemuneraciones { get; init; }
    public bool ConfirmarInconsistencia { get; init; }
    public byte[]? RowVersion { get; init; }
    public string? Actor { get; init; }
}

public sealed class RegistrarGestionFinanzasRequest
{
    public DateOnly? FechaEnvioListaFinanzas { get; init; }
    public bool? MacrosEnviadasFinanzas { get; init; }
    public DateOnly? FechaEnvioMacrosFinanzas { get; init; }
    public bool? TieneDescuentoEquipo { get; init; }
    public byte[]? RowVersion { get; init; }
    public string? Actor { get; init; }
}

public sealed class RegistrarPagoRequest
{
    public DateOnly FechaPago { get; init; }
    public byte[]? RowVersion { get; init; }
    public string? Actor { get; init; }
}

public sealed class CorregirPagoRequest
{
    public DateOnly FechaPago { get; init; }
    public string Motivo { get; init; } = string.Empty;
    public byte[]? RowVersion { get; init; }
    public string? Actor { get; init; }
}
public sealed class ConfirmarAusenciaActivosRequest
{
    public string Motivo { get; init; } = string.Empty;
    public string? Actor { get; init; }
}

public sealed class DiagnosticoExpedientesDto
{
    public int Total { get; init; }
    public int SinFechaIngreso { get; init; }
    public int SinFechaCese { get; init; }
    public int SinCompany { get; init; }
    public int SinExpedienteClave { get; init; }
    public int SinVinculoLaboralId { get; init; }
    public int SinVerificacionBUK { get; init; }
    public int SinVerificacionActivos { get; init; }
    public int PosiblesDuplicados { get; init; }
    public IReadOnlyList<string> Muestras { get; init; } = [];
}

public sealed class VerificacionActivosResultDto
{
    public int CesadoProcesoID { get; init; }
    public string EstadoVerificacion { get; init; } = string.Empty;
    public bool TieneActivoVerificado { get; init; }
    public bool TieneActivoEmpresa { get; init; }
    public int ActivosTotal { get; init; }
    public int ActivosPendientes { get; init; }
    public int ActivosDesasignados { get; init; }
    public int KardexTotal { get; init; }
    public int SolicitudesTotal { get; init; }
    public IReadOnlyList<string> Discrepancias { get; init; } = [];
    public IReadOnlyList<string> Observaciones { get; init; } = [];
}

public sealed class LiberacionEvaluacionDto
{
    public int CesadoProcesoID { get; init; }
    public bool NoRequiereLiberacionPorActivos { get; init; }
    public bool PuedeProponerLiberacion { get; init; }
    public bool RequiereRevision { get; init; }
    public string EstadoPropuesto { get; init; } = string.Empty;
    public string EstadoVerificacionActivos { get; init; } = string.Empty;
    public int ActivosPendientes { get; init; }
    public int SolicitudesRelevantes { get; init; }
    public int SolicitudesResueltas { get; init; }
    public IReadOnlyList<string> Pendientes { get; init; } = [];
    public IReadOnlyList<string> Observaciones { get; init; } = [];
}

public sealed class SincronizacionResultDto
{
    public int Leidos { get; init; }
    public int Insertados { get; init; }
    public int Actualizados { get; init; }
    public int Omitidos { get; init; }
    public bool Exito { get; init; }
    public string? Error { get; init; }
    public string? Detalle { get; init; }
}

public sealed class BukEmpleadoLocalDto
{
    public int EmployeeID { get; init; }
    public string? TipoDocumento { get; init; }
    public string? Documento { get; init; }
    public string? Nombre { get; init; }
    public string? Cargo { get; init; }
    public string? CompanyName { get; init; }
    public string? Status { get; init; }
    public DateOnly? HireDate { get; init; }
    public DateOnly? FechaCese { get; init; }
    public int? CompanyID { get; init; }
    public int Expedientes { get; init; }
}

public sealed class BukVinculoDto
{
    public int EmployeeID { get; init; }
    public int? CompanyID { get; init; }
    public string? CompanyName { get; init; }
    public string? TipoDocumento { get; init; }
    public string? Documento { get; init; }
    public string? Nombre { get; init; }
    public string? Status { get; init; }
    public DateOnly? FechaIngreso { get; init; }
    public DateOnly? FechaCese { get; init; }
    public string? MotivoCese { get; init; }
    public bool Activo { get; init; }
    public bool Cesado { get; init; }
    public bool ExisteLocalmente { get; init; }
}

public sealed class BukRefrescoResultDto
{
    public int EmployeeID { get; init; }
    public bool Encontrado { get; init; }
    public bool Actualizado { get; init; }
    public bool CeseAplicado { get; init; }
    public bool ContinuabaActivo { get; init; }
    public string? Status { get; init; }
    public DateOnly? FechaCese { get; init; }
    public string? Motivo { get; init; }
}

public sealed class BukConnectionDto
{
    public int ConnectionId { get; init; }
    public string ConnectionName { get; init; } = string.Empty;
}

public sealed class CesadoDuplicadoDto
{
    public bool ExisteExacto { get; init; }
    public bool ExistePotencial { get; init; }
    public int? CesadoProcesoID { get; init; }
    public string? Mensaje { get; init; }
}
public sealed class CrearCesadoDesdeBukRequest
{
    public int ConnectionId { get; init; }
    public int EmployeeID { get; init; }
    public int? CompanyID { get; init; }
    public string? TipoDocumento { get; init; }
    public string Documento { get; init; } = string.Empty;
    public DateOnly FechaIngreso { get; init; }
    public DateOnly FechaCese { get; init; }
    public string? MotivoCese { get; init; }
    public string Periodo { get; init; } = string.Empty;
    public bool? Liquidacion { get; init; }
    public bool TieneActivoEmpresa { get; init; }
    public string? ComentariosRemuneraciones { get; init; }
    public string? Actor { get; init; }
}
public sealed class CesadoExpedienteQuery
{
    public string? Term { get; init; }
    public string? TipoDocumento { get; init; }
    public string? Periodo { get; init; }
    public string? EstadoGeneral { get; init; }
    public string? EstadoVerificacionBUK { get; init; }
    public string? EstadoVerificacionActivos { get; init; }
    public string? Liberacion { get; init; }
    public string? Liquidacion { get; init; }
    public string? Pago { get; init; }
    public string? Origen { get; init; }
    public bool? SeguimientoActivo { get; init; }
    public bool? ConActivosPendientes { get; init; }
    public bool? EnDevolucion { get; init; }
    public bool? PendientesLiberacion { get; init; }
    public bool? ConDiscrepancias { get; init; }
    public bool? PendientesEvaluacionLiquidacion { get; init; }
    public bool? ListosParaGestionPago { get; init; }
    public bool? MacrosEnviadas { get; init; }
    public bool? DescuentoEquipo { get; init; }
    public bool IncludeFinancial { get; init; }
    public DateOnly? FechaCeseDesde { get; init; }
    public DateOnly? FechaCeseHasta { get; init; }
    public int? CompanyID { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? SortBy { get; init; }
    public bool SortDescending { get; init; }
}

public sealed class CesadoExpedientePageDto
{
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public IReadOnlyList<CesadoExpedienteResumenDto> Items { get; init; } = [];
    public CesadoIndicadoresDto Indicadores { get; init; } = new();
}

public sealed class CesadoIndicadoresDto
{
    public int Total { get; init; }
    public int PendientesVerificacion { get; init; }
    public int ConActivosPendientes { get; init; }
    public int ConPagoRegistrado { get; init; }
    public int EnDevolucion { get; init; }
    public int PendientesLiberacion { get; init; }
    public int ConDiscrepancias { get; init; }
    public int PendientesEvaluacionLiquidacion { get; init; }
    public int ListosParaGestionPago { get; init; }
}
public sealed class DiagnosticoCeseDto
{
    public string Modo { get; init; } = string.Empty;
    public string? Documento { get; init; }
    public int? CesadoProcesoID { get; init; }
    public bool SoloLectura { get; init; } = true;
    public DateTime GeneradoEl { get; init; }
    public DiagnosticoEmpleadoDto? Empleado { get; init; }
    public IReadOnlyList<DiagnosticoExpedienteDto> Expedientes { get; init; } = [];
    public IReadOnlyList<DiagnosticoBukItemDto> Buk { get; init; } = [];
    public IReadOnlyList<DiagnosticoKardexDto> KardexZoho { get; init; } = [];
    public IReadOnlyList<DiagnosticoKardexDto> KardexLocal { get; init; } = [];
    public IReadOnlyList<DiagnosticoSolicitudDto> SolicitudesZoho { get; init; } = [];
    public IReadOnlyList<DiagnosticoSolicitudDto> SolicitudesLocales { get; init; } = [];
    public IReadOnlyList<string> AsociacionesAmbiguas { get; init; } = [];
    public IReadOnlyList<string> Errores { get; init; } = [];
}

public sealed class DiagnosticoEmpleadoDto
{
    public int EmployeeID { get; init; }
    public string? Documento { get; init; }
    public string? Nombre { get; init; }
    public string? Status { get; init; }
    public DateOnly? HireDate { get; init; }
    public DateOnly? FechaCese { get; init; }
    public string? MotivoCese { get; init; }
    public int? CompanyID { get; init; }
    public string? CompanyName { get; init; }
    public int Expedientes { get; init; }
}

public sealed class DiagnosticoExpedienteDto
{
    public int CesadoProcesoID { get; init; }
    public int EmployeeID { get; init; }
    public string? Documento { get; init; }
    public DateOnly? FechaIngreso { get; init; }
    public DateOnly? FechaCese { get; init; }
    public int? CompanyID { get; init; }
    public string? CompanyName { get; init; }
    public string EstadoGeneral { get; init; } = string.Empty;
    public string EstadoVerificacionBUK { get; init; } = string.Empty;
    public string EstadoVerificacionActivos { get; init; } = string.Empty;
    public bool TieneActivoEmpresa { get; init; }
    public bool? TieneActivoVerificado { get; init; }
    public bool SeguimientoActivo { get; init; }
    public string? Origen { get; init; }
    public string? ObservacionVerificacion { get; init; }
    public DiagnosticoBukItemDto? RelacionIdentificada { get; init; }
    public VerificacionActivosResultDto? Verificacion { get; init; }
    public LiberacionEvaluacionDto? Liberacion { get; init; }
    public IReadOnlyList<DiagnosticoEquipoDto> Equipos { get; init; } = [];
    public IReadOnlyList<DiagnosticoSolicitudDto> SolicitudesRelevantes { get; init; } = [];
    public IReadOnlyList<DiagnosticoSolicitudDescartadaDto> SolicitudesDescartadas { get; init; } = [];
    public IReadOnlyList<string> Discrepancias { get; init; } = [];
    public IReadOnlyList<string> Observaciones { get; init; } = [];
    public IReadOnlyList<string> MotivosResultado { get; init; } = [];
}

public sealed class DiagnosticoBukItemDto
{
    public int EmployeeID { get; init; }
    public int? CompanyID { get; init; }
    public string? Documento { get; init; }
    public string? Nombre { get; init; }
    public string? Status { get; init; }
    public DateOnly? FechaIngreso { get; init; }
    public DateOnly? FechaCese { get; init; }
    public string? MotivoCese { get; init; }
    public bool Activo { get; init; }
    public bool Cesado { get; init; }
    public bool ExisteLocalmente { get; init; }
    public bool? CoincideConExpediente { get; init; }
}

public sealed class DiagnosticoKardexDto
{
    public string ZohoRecordId { get; init; } = string.Empty;
    public string Documento { get; init; } = string.Empty;
    public string? NombreCompleto { get; init; }
    public string? EstatusTrabajador { get; init; }
    public string? EstatusAtencion { get; init; }
    public string? EstatusGeneralTrabajador { get; init; }
    public string? ValidacionFinanzas { get; init; }
    public DateOnly? FechaIngreso { get; init; }
    public DateOnly? FechaCese { get; init; }
    public DateOnly? FechaLiberacionLiquidacion { get; init; }
    public DateTime? UltimaActividadZoho { get; init; }
    public int EquiposTotal { get; init; }
    public string Origen { get; init; } = string.Empty;
}

public sealed class DiagnosticoEquipoDto
{
    public string KardexRecordId { get; init; } = string.Empty;
    public string DetalleRecordId { get; init; } = string.Empty;
    public string TipoActivo { get; init; } = string.Empty;
    public string? IdentificadorActivo { get; init; }
    public string? NumeroSerie { get; init; }
    public string EstatusActivo { get; init; } = string.Empty;
    public DateOnly? FechaAsignacion { get; init; }
    public DateOnly? FechaDesasignacion { get; init; }
    public string? AsignacionEn { get; init; }
    public string? Observaciones { get; init; }
    public bool Incluido { get; init; }
    public string? MotivoDescarte { get; init; }
}

public sealed class DiagnosticoSolicitudDto
{
    public string ZohoRecordId { get; init; } = string.Empty;
    public string? NroSolicitud { get; init; }
    public string? TipoSolicitud { get; init; }
    public string? DetalleSolicitud { get; init; }
    public string EstadoGeneral { get; init; } = string.Empty;
    public DateTime? FechaHoraSolicitud { get; init; }
    public DateTime? FechaHoraAtencion { get; init; }
    public int? CesadoID { get; init; }
    public bool Relevante { get; init; }
    public bool Huerfana { get; init; }
    public string? MensajePublico { get; init; }
    public string? Origen { get; init; }
}

public sealed class DiagnosticoSolicitudDescartadaDto
{
    public string ZohoRecordId { get; init; } = string.Empty;
    public string? NroSolicitud { get; init; }
    public string EstadoGeneral { get; init; } = string.Empty;
    public string Motivo { get; init; } = string.Empty;
}
