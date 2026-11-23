namespace Ibr.Application.Remuneraciones;

/// <summary>
/// Paso 1 del asistente de importaci贸n: recibe un Excel, lo guarda en staging y compara contra la
/// versi贸n vigente del ledger para devolver las diferencias. No publica nada.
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
    /// relaci贸n. Devuelve el resumen por empleado (d铆as Adelantadas/Legales y sobrantes pendientes).
    /// </summary>
    Task<ImportacionMapeoDto> MapearSolicitudesAsync(int loteId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asignaci贸n manual de una solicitud a un periodo del staging, para cuando el FIFO no cuadra.
    /// </summary>
    Task<ImportacionAsignacionDto> AsignarSolicitudAsync(
        int solicitudId,
        int loteId,
        string periodo,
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
/// Una diferencia puntual entre el Excel subido y la versi贸n vigente: empleado, periodo y bolsa,
/// el campo que cambi贸 y los valores actual/nuevo. <c>ValorActual</c> es null cuando la fila no
/// exist铆a en la base.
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

/// <summary>Resultado de una asignaci髇 manual de solicitud.</summary>
public sealed record ImportacionAsignacionDto(
    int LoteId,
    int SolicitudId,
    int? EmployeeId,
    string Periodo,
    string EstadoMapeo);
