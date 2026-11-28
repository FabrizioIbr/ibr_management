namespace Ibr.Application.Remuneraciones;

/// <summary>
/// Mesa de trabajo de Remuneraciones: lecturas del ledger final y de las solicitudes,
/// conciliación de los 5 filtros y acciones puntuales por colaborador. No reemplaza al
/// consolidador de C4: expone lo ya calculado y permite corregir una celda con bitácora.
/// </summary>
public interface IRemuneracionesWorkbenchService
{
    /// <summary>Busca colaboradores por nombre o documento y cuenta sus discrepancias.</summary>
    Task<IReadOnlyList<EmpleadoWorkbenchDto>> SearchEmployeesAsync(
        string term,
        CancellationToken cancellationToken = default);

    /// <summary>Periodos presentes en <c>Vacaciones_LedgerFinal</c>, del más reciente al más antiguo.</summary>
    Task<IReadOnlyList<PeriodoWorkbenchDto>> GetPeriodosAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Ledger final y solicitudes de un colaborador. Si <paramref name="period"/> viene informado,
    /// el ledger se limita a ese periodo; las solicitudes se muestran siempre completas.
    /// </summary>
    Task<EmpleadoWorkbenchDetalleDto?> GetEmpleadoDetalleAsync(
        int employeeId,
        string? period,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Listado global del Ledger final vigente, con el nombre y documento del colaborador.
    /// Permite filtrar por periodo y por DNI/nombre sin exigir una búsqueda previa.
    /// </summary>
    Task<IReadOnlyList<LedgerEmpleadoRowDto>> GetLedgerAsync(
        string? period,
        string? search,
        int limit = 1000,
        CancellationToken cancellationToken = default);

    /// <summary>Estado de los 5 filtros de conciliación del colaborador.</summary>
    Task<ConciliacionEmpleadoDto?> GetConciliacionAsync(
        int employeeId,
        CancellationToken cancellationToken = default);

    /// <summary>Discrepancias globales de un filtro (Compras o Acumulaciones).</summary>
    Task<ConciliacionFiltroGlobalDto> GetConciliacionPorFiltroAsync(
        string concepto,
        int limite = 200,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Auditoría global de solo lectura: todas las filas de <c>Vacaciones_Conciliacion</c> con el
    /// nombre del colaborador, el filtro (F1…F5), el periodo y el detalle en lenguaje de negocio.
    /// </summary>
    Task<IReadOnlyList<AuditoriaGlobalRowDto>> GetAuditoriaGlobalAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Edita una celda numérica del ledger final, actualiza <c>CalculadoEl</c> y deja el evento con
    /// el valor anterior en el log estructurado. La bitácora persistente queda para la fase en que
    /// se cree su tabla (ver <see cref="BitacoraLedger"/>).
    /// </summary>
    Task<LedgerCellUpdateResultDto> UpdateLedgerCellAsync(
        int ledgerId,
        LedgerCellUpdateRequest request,
        CancellationToken cancellationToken = default,
        int? performedByUserId = null);

    /// <summary>
    /// Sincroniza periodos y solicitudes de UN colaborador contra la conexión Buk habilitada,
    /// audita sus 5 filtros contra el Historial Corregido (C4) y deja la conciliación al día.
    /// </summary>
    Task<SyncEmpleadoResultDto> SyncEmployeeAsync(
        int employeeId,
        CancellationToken cancellationToken = default,
        int? performedByUserId = null);

    /// <summary>Borra las filas de <c>Vacaciones_Conciliacion</c> del colaborador.</summary>
    Task<DeleteAuditoriaResultDto> DeleteAuditoriaAsync(
        int employeeId,
        CancellationToken cancellationToken = default,
        int? performedByUserId = null);
}
