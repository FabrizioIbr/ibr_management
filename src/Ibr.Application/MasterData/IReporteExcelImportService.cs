namespace Ibr.Application.MasterData;

/// <summary>
/// Capa 1 (Excel): importa el reporte maestro <b>crudo</b> a <c>Vacaciones_ReporteExcel</c>.
/// Sin cálculos, sin fusiones de bolsas y sin tocar las demás capas: guarda una fila por cada
/// fila del Excel (DNI × Periodo × Tipo) tal cual viene.
/// </summary>
public interface IReporteExcelImportService
{
    /// <summary>Ruta resuelta y número de filas del Excel, sin escribir en la base.</summary>
    Task<ReporteExcelPreview> PrevisualizarAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Lee el Excel y guarda todas sus filas en crudo en <c>Vacaciones_ReporteExcel</c> con un
    /// nuevo lote. Devuelve el resultado con la trazabilidad del lote y los DNIs sin match.
    /// </summary>
    Task<ReporteExcelImportResult> ImportarCrudoAsync(DateOnly fechaCorte, CancellationToken cancellationToken = default);
}

/// <summary>Vista previa de lectura del Excel (no escribe).</summary>
public sealed record ReporteExcelPreview(
    string Archivo,
    int FilasConDni,
    int DnisUnicos,
    int DnisSinMatchEnEmpleados,
    IReadOnlyList<string> MuestraSinMatch);

/// <summary>Resultado de la inyección cruda del Excel en C1.</summary>
public sealed record ReporteExcelImportResult(
    int LoteId,
    DateOnly FechaCorte,
    string Archivo,
    DateTime ImportadoEl,
    int FilasInsertadas,
    int FilasConEmpleado,
    int FilasSinEmpleado,
    IReadOnlyList<string> DnisSinMatch);
