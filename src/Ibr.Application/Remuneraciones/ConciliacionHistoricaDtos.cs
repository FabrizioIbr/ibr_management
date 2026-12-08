namespace Ibr.Application.Remuneraciones;

/// <summary>Tipo de registro histórico conciliado.</summary>
public static class ConciliacionHistoricaTipo
{
    public const string Compra = "Compra";
    public const string Acumulacion = "Acumulacion";
}

/// <summary>
/// Clasificación de un registro histórico frente al Ledger y a las tablas documentales. Nunca es
/// una orden de contabilización.
/// </summary>
public static class ConciliacionHistoricaClasificacion
{
    public const string ContabilizadaIdentificada = "Contabilizada e identificada";
    public const string ContabilizadaPendienteDocumento = "Contabilizada, pendiente de documento";
    public const string PendienteImputacion = "Pendiente de imputación";
    public const string PosibleDuplicidad = "Posible duplicidad";
    public const string DiferenciaFuentes = "Diferencia entre fuentes";
    public const string EvidenciaInsuficiente = "Evidencia insuficiente";
    public const string ConvenioAcreditado = "Convenio acreditado";
    public const string AcumulacionHistoricaReconocida = "Acumulación histórica reconocida";
    public const string ProteccionPendienteAcreditar = "Protección pendiente de acreditar";
}

public static class ConciliacionHistoricaDestino
{
    public const string AcuerdosCompra = "Acuerdos_Compra";
    public const string ConveniosAcumulacion = "Convenios_Acumulacion";
    public const string Ninguno = "Ninguno";
}

public static class ConciliacionHistoricaAccion
{
    public const string Ninguna = "No incorporar: ya contabilizado";
    public const string VincularDocumento = "Vincular documento al movimiento existente";
    public const string RevisarPeriodo = "Revisar período/vínculo antes de imputar";
    public const string NoIncorporarDuplicado = "No incorporar: duplicado de otra fuente";
    public const string NoIncorporarAmbiguo = "No incorporar: evidencia insuficiente";
    public const string RegistrarConvenioSinImpacto = "Registrar convenio sin impacto contable";
    public const string AcreditarProteccion = "Acreditar documento antes de declarar protección";
}

/// <summary>Fila original de Excel usada como fuente del inventario histórico.</summary>
public sealed record RegistroFuenteHistoricaDto(
    string Archivo,
    string Hoja,
    int Fila,
    string Tipo,
    string Documento,
    string Colaborador,
    string Periodo,
    string CategoriaOriginal,
    decimal Dias,
    DateOnly? FechaInicio,
    DateOnly? FechaFin,
    string Clave);

/// <summary>Empleado y vínculo resueltos para el conjunto de DNIs del inventario.</summary>
public sealed record EmpleadoHistoricoDto(
    int EmployeeId,
    string Documento,
    string NombreCompleto,
    string? EstadoLaboral,
    string? VinculoLaboralId);

/// <summary>Asiento contable relevante para conciliar compras/acumulaciones históricas.</summary>
public sealed record MovimientoHistoricoDto(
    int Id,
    int EmployeeId,
    string Type,
    string? Bag,
    string? Period,
    string? EarningPeriodId,
    decimal Days,
    string State,
    string? ReferenceType,
    int? ReferenceId,
    int? ReversalOfMovementId,
    string? SourceRecordKey,
    string? SourceSystem);

/// <summary>Fila del Ledger V2 vigente usada para calcular saldo y reconocimiento.</summary>
public sealed record LedgerHistoricoDto(
    int EmployeeId,
    string Period,
    string? EarningPeriodId,
    string? VinculoLaboralId,
    string BagType,
    decimal CompensatedDays,
    decimal AccumulatedDays,
    decimal PendingBalance);

/// <summary>Acuerdo de compra o convenio ya registrado localmente.</summary>
public sealed record AcuerdoHistoricoDto(
    int Id,
    string Tipo,
    int EmployeeId,
    string Period,
    decimal Dias,
    bool DocumentoFirmado,
    bool DocumentoSubidoBuk,
    string Estado,
    bool EsHistorico,
    string? EstadoContable,
    string? SourceRecordKey,
    int? MovementId);

/// <summary>Evidencia complementaria agregada por empleado/período.</summary>
public sealed record EvidenciaHistoricaDto(
    int EmployeeId,
    string Period,
    decimal DiasAcumulacion,
    decimal DiasVenta,
    decimal DiasAcVn);

/// <summary>
/// Propuesta de incorporación histórica por registro. Es determinista y de solo lectura. Los
/// registros ya contabilizados deben tener <see cref="ImpactoContable"/> exactamente cero.
/// </summary>
public sealed record ConciliacionHistoricaRegistroDto(
    string Id,
    string Tipo,
    int? EmployeeId,
    string Documento,
    string Colaborador,
    string? EstadoLaboral,
    string? VinculoLaboralId,
    string? Periodo,
    string CategoriaOriginal,
    string CategoriaNormalizada,
    decimal Dias,
    string Archivo,
    string Hoja,
    int Fila,
    DateOnly? FechaInicio,
    DateOnly? FechaFin,
    DateOnly? FechaDocumento,
    string? DocumentoLegal,
    int? MovimientoContableId,
    decimal DiasReconocidosLedger,
    string? EvidenciaBuk,
    string NivelConfianza,
    string Clasificacion,
    string TablaDestino,
    string AccionPropuesta,
    decimal ImpactoContable,
    decimal? SaldoActual,
    decimal? SaldoProyectado,
    string Motivo,
    string? EvidenciaPendiente,
    string? CoincideCon,
    string? DuplicadoDe,
    string? SourceRecordKey = null);

public sealed record ConciliacionHistoricaFuenteResumenDto(string Fuente, int Registros, decimal Dias);

public sealed record ConciliacionHistoricaResumenDto(
    IReadOnlyList<ConciliacionHistoricaFuenteResumenDto> ComprasPorFuente,
    IReadOnlyList<ConciliacionHistoricaFuenteResumenDto> AcumulacionesPorFuente,
    int ComprasRegistrosOriginales,
    decimal ComprasDiasOriginales,
    int ComprasCoincidentes,
    int ComprasUnicas,
    int ComprasYaContabilizadas,
    int ComprasIncorporablesSinImpacto,
    int ComprasPendientesConciliacion,
    int AcumulacionesRegistrosOriginales,
    decimal AcumulacionesDiasOriginales,
    int AcumulacionesCoincidentes,
    int ConveniosAcreditados,
    int AcumulacionesSinDocumentacionSuficiente,
    int AcumulacionesIncorporablesSinImpacto,
    int EvidenciaDiariaSheet2Registros,
    decimal EvidenciaDiariaSheet2Dias);

/// <summary>Inventario consolidado de compras y acumulaciones históricas (solo lectura).</summary>
public sealed record ConciliacionHistoricaInventarioDto(
    IReadOnlyList<ConciliacionHistoricaRegistroDto> Registros,
    ConciliacionHistoricaResumenDto Resumen,
    IReadOnlyList<string> Advertencias,
    bool EsSimulacion);

/// <summary>Solicitud explícita de incorporación documental histórica.</summary>
public sealed record ConciliacionHistoricaIncorporacionInput(
    bool Confirmar,
    string AutorizadoPor,
    string? Motivo = null,
    IReadOnlyList<string>? SourceRecordKeys = null);

public sealed record ConciliacionHistoricaIncorporacionItemDto(
    string SourceRecordKey,
    string Tipo,
    int? EmployeeId,
    string? Periodo,
    decimal Dias,
    string Clasificacion,
    string Resultado,
    string? Detalle);

/// <summary>
/// Resultado transaccional de la incorporación. No contiene movimientos nuevos: los históricos
/// ya contabilizados se registran con impacto cero.
/// </summary>
public sealed record ConciliacionHistoricaIncorporacionResultDto(
    bool Ejecutada,
    string Estado,
    string Mensaje,
    int ComprasInsertadas,
    decimal ComprasDias,
    int ConveniosInsertados,
    decimal ConveniosDias,
    int Omitidos,
    IReadOnlyList<ConciliacionHistoricaIncorporacionItemDto> Items,
    IReadOnlyList<string> Errores);

/// <summary>Actualización documental posterior de un registro histórico ya incorporado.</summary>
public sealed record ConciliacionHistoricaDocumentoInput(
    int Id,
    string Tipo,
    DateOnly FechaDocumento,
    string? NumeroDocumentoLegal,
    bool DocumentoFirmado,
    bool DocumentoSubidoBuk,
    string AutorizadoPor);
