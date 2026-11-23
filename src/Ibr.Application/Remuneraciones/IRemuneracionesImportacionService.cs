namespace Ibr.Application.Remuneraciones;

/// <summary>
/// Paso 1 del asistente de importación: recibe un Excel, lo guarda en staging y compara contra la
/// versión vigente del ledger para devolver las diferencias. No publica nada.
/// </summary>
public interface IRemuneracionesImportacionService
{
    Task<ImportacionPreviewDto> PrevisualizarAsync(
        ImportacionArchivo archivo,
        DateOnly fechaCorte,
        string importadoPor,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Paso 2: asigna FIFO las solicitudes aprobadas a los periodos del staging del lote y guarda la
    /// relación. Devuelve el resumen por empleado (días Adelantadas/Legales y sobrantes pendientes).
    /// </summary>
    Task<ImportacionMapeoDto> MapearSolicitudesAsync(int loteId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asignación manual de una solicitud a un periodo del staging, para cuando el FIFO no cuadra.
    /// </summary>
    Task<ImportacionAsignacionDto> AsignarSolicitudAsync(
        int solicitudId,
        int loteId,
        string periodo,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Paso 3a: valida que cada fila con días Compensados tenga un acuerdo de compra que lo respalde.
    /// Las filas sin respaldo quedan marcadas con <c>EstadoValidacion = Error_Compra</c>.
    /// </summary>
    Task<ImportacionValidacionComprasDto> ValidarComprasAsync(int loteId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Paso 3b: convierte filas de <c>Legales vencidas</c> seleccionadas por el usuario a
    /// <c>Legales_Acumuladas</c>, moviendo sus días de Vencidas a Acumuladas y dejando evidencia.
    /// </summary>
    Task<ImportacionAcumuladasDto> ProcesarAcumuladasAsync(
        int loteId,
        IReadOnlyList<int> filasStagingSeleccionadas,
        CancellationToken cancellationToken = default);
}

/// <summary>Archivo Excel recibido por el endpoint (se lee del stream, no se guarda en disco).</summary>
public sealed record ImportacionArchivo(Stream Contenido, string NombreArchivo);

/// <summary>Resultado del paso 1: trazabilidad del lote de staging y lista de diferencias.</summary>
public sealed record ImportacionPreviewDto(
    int LoteId,
    string NombreArchivo,
    string HashArchivo,
    DateOnly FechaCorte,
    int FilasLeidas,
    int FilasSinEmpleado,
    int Diferencias,
    IReadOnlyList<ImportacionDiferenciaDto> Cambios,
    IReadOnlyList<string> DnisSinMatch);

/// <summary>
/// Una diferencia puntual entre el Excel subido y la versión vigente: empleado, periodo y bolsa,
/// el campo que cambió y los valores actual/nuevo. <c>ValorActual</c> es null cuando la fila no
/// existía en la base.
/// </summary>
public sealed record ImportacionDiferenciaDto(
    int? EmployeeId,
    string Documento,
    string? Empleado,
    string Periodo,
    string TipoBolsa,
    string Campo,
    decimal? ValorActual,
    decimal? ValorNuevo);

/// <summary>Resumen global del paso 2 (mapeo FIFO de solicitudes).</summary>
public sealed record ImportacionMapeoDto(
    int LoteId,
    int Empleados,
    int SolicitudesMapeadas,
    int SolicitudesPendientes,
    decimal DiasAdelantadas,
    decimal DiasLegales,
    decimal DiasPendientes,
    IReadOnlyList<ImportacionMapeoEmpleadoDto> Detalle);

/// <summary>Resumen del mapeo para un empleado, con el texto listo para mostrar en el stepper.</summary>
public sealed record ImportacionMapeoEmpleadoDto(
    int EmployeeId,
    string Empleado,
    decimal DiasTomadas,
    int SolicitudesMapeadas,
    int SolicitudesPendientes,
    decimal DiasAdelantadas,
    decimal DiasLegales,
    decimal DiasPendientes,
    string Resumen);

/// <summary>Resultado de una asignaci�n manual de solicitud.</summary>
public sealed record ImportacionAsignacionDto(
    int LoteId,
    int SolicitudId,
    int? EmployeeId,
    string Periodo,
    string EstadoMapeo);

/// <summary>Resultado de la validaci�n de compras (d�as compensados).</summary>
public sealed record ImportacionValidacionComprasDto(
    int LoteId,
    int FilasRevisadas,
    int FilasCorrectas,
    int FilasConError,
    IReadOnlyList<ImportacionErrorCompraDto> Errores);

/// <summary>Fila de staging cuya compensaci�n no coincide con un acuerdo de compra.</summary>
public sealed record ImportacionErrorCompraDto(
    int StagingId,
    int? EmployeeId,
    string? Empleado,
    string Periodo,
    decimal DiasCompensados,
    decimal DiasAcuerdo,
    string Detalle);

/// <summary>Resultado de la conversi�n manual de vencidas a acumuladas.</summary>
public sealed record ImportacionAcumuladasDto(
    int LoteId,
    int FilasConvertidas,
    decimal DiasConvertidos,
    IReadOnlyList<int> Filas);
