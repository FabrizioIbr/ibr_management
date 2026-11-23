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
