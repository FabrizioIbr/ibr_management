namespace Ibr.Application.Vacations;

/// <summary>Resultado de una consolidación de la Capa 4.</summary>
public sealed record LedgerConsolidationResult(
    int LoteOrigen,
    int EmpleadosProcesados,
    int FilasLegales,
    int FilasLegalesVencidas,
    int FilasTotales,
    DateTime CalculadoEl);

/// <summary>Resultado de la consolidación FINAL de C4 (espejo C1 + ajustes de ApiBuk y C2).</summary>
public sealed record ConsolidacionFinalC4Result(
    int LoteOrigen,
    int EmpleadosEnC4,
    int FilasLegales,
    int FilasLegalesVencidas,
    int FilasTotales,
    int TruncasActualizadas,
    int AcumulacionesActualizadas,
    int ComprasActualizadas,
    DateTime CalculadoEl);

/// <summary>Resultado de la auditoría de un solo colaborador contra el Historial Corregido (C4).</summary>
public sealed record AuditoriaEmpleadoResult(int EmployeeId, int TotalFilas);

/// <summary>
/// Construye <c>Vacaciones_LedgerFinal</c> (Capa 4) como espejo de la Capa 1 (Excel).
/// </summary>
public interface IVacationLedgerConsolidator
{
    /// <summary>
    /// Camino feliz: copia las filas de <c>Vacaciones_ReporteExcel</c> (lote indicado o el último)
    /// a <c>Vacaciones_LedgerFinal</c> fila por fila (Legales y Legales vencidas), con todas las
    /// columnas del Excel. <c>Acumuladas = 0</c> y sin conciliación contra C2/C3 en esta fase.
    /// Solo entran los empleados cuyo DNI resolvió a un empleado (EmployeeID no nulo) y cuya fila
    /// trae <c>Periodo</c>. Es idempotente: reemplaza las filas C4 de los empleados afectados.
    /// </summary>
    Task<LedgerConsolidationResult> ConsolidarCaminoFelizAsync(
        int? loteId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validación matemática en frío (no escribe nada). Por cada empleado resuelto del lote compara
    /// las <c>Tomadas</c> de TODAS las bolsas (Legales + Legales vencidas) en C1 (Excel) contra la
    /// suma de <c>WorkingDays</c> de la vista <c>vw_Solicitudes_Vacaciones_Limpio</c>, considerando solo
    /// solicitudes <c>TipoSolicitud='Actual'</c> (excluye reingresos históricos) estrictamente
    /// <c>approved</c> — las <c>pre_approved</c>/<c>submitted</c> no restan saldo en C4 —, sin filtro
    /// de fecha (Buk descuenta al aprobar, futuro incluido).
    /// </summary>
    /// <summary>
    /// Auditoría de descuadres con 5 filtros exactos, por empleado y por año de periodo. Regla del
    /// reingreso: NINGÚN periodo anterior al <c>HireDate</c> del empleado cuenta (Buk y el Excel pueden
    /// arrastrar anualidades de una tenencia previa; las solicitudes antiguas ya se excluyen con
    /// <c>TipoSolicitud='Historica'</c>). Agrupa
    /// <c>Vacaciones_ApiBuk</c> por el año de <c>period_start_date</c> y contra <c>Vacaciones_ReporteExcel</c>
    /// (C1). La bolsa de cada fila la decide el catálogo dinámico de definiciones de Buk (sin whitelist
    /// de DefinitionID): proporcional → Truncas (no se audita); tipo/nombre "vencida" → Vencidas; el
    /// resto (Def 8, 12, …) → Legales. Evalúa: Legales (Ganadas vs devengos de defs normales no
    /// compensadas), Vencidas (Vencidas vs defs vencidas), Solicitudes (Tomadas Legales+Vencidas vs
    /// WorkingDays estrictamente approved), Compras (Compensadas vs defs normales compensadas, con
    /// Acuerdos_Compra de referencia) y Acumulaciones (Vencidas vs Convenios_Acumulacion).
    /// NO audita Truncas. Idempotente por lote: reemplaza las filas de <c>Vacaciones_Conciliacion</c>
    /// del lote con las líneas descuadradas.
    /// </summary>
    Task<AuditoriaFiltrosReport> AuditarDescuadresAsync(
        int? loteId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Auditoría de los 5 filtros para UN colaborador usando el Historial Corregido (C4) como
    /// fuente esperada. Compara C4 contra Buk (C3) y contra Compras/Convenios (C2), aplicando la
    /// regla del reingreso (nada anterior al <c>HireDate</c> cuenta). Reemplaza
    /// únicamente las filas de <c>Vacaciones_Conciliacion</c> de ese empleado y devuelve cuántas
    /// discrepancias quedaron.
    /// </summary>
    Task<AuditoriaEmpleadoResult> AuditarEmpleadoContraC4Async(
        int employeeId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Consolidación FINAL de C4: (1) limpia el lote y copia TODAS las filas de C1 (Legales y
    /// Legales vencidas) tal cual; (2) reemplaza <c>Truncas</c> del periodo actual con el
    /// <c>EarnedDays</c> proporcional de <c>Vacaciones_ApiBuk</c>; (3) por cada <c>Convenios_Acumulacion</c>
    /// suma 1 año al <c>MaximoGoce</c> de su fila <c>Legales_Vencidas</c>; (4) por cada <c>Acuerdos_Compra</c>
    /// fija <c>Compensadas</c> en su fila <c>Legales</c>. NO toca <c>Vacaciones_Conciliacion</c> (eso lo
    /// gobierna <see cref="AuditarDescuadresAsync"/>). Idempotente por lote.
    /// </summary>
    Task<ConsolidacionFinalC4Result> ConsolidarFinalAsync(
        int? loteId = null,
        CancellationToken cancellationToken = default);
}
