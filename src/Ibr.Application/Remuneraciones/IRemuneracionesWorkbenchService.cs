namespace Ibr.Application.Remuneraciones;

/// <summary>
/// Mesa de trabajo de Remuneraciones: lecturas del ledger final y de las solicitudes, y
/// edicion puntual de una celda con registro en el log estructurado.
/// </summary>
public interface IRemuneracionesWorkbenchService
{
    /// <summary>Busca colaboradores por nombre o documento.</summary>
    Task<IReadOnlyList<EmpleadoWorkbenchDto>> SearchEmployeesAsync(
        string term,
        CancellationToken cancellationToken = default);

    /// <summary>Periodos presentes en <c>Vacaciones_LedgerFinal</c>, del mas reciente al mas antiguo.</summary>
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
    /// </summary>
    Task<IReadOnlyList<LedgerEmpleadoRowDto>> GetLedgerAsync(
        string? period,
        string? search,
        int limit = 1000,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Edita una celda numerica del ledger final, actualiza <c>CalculadoEl</c> y deja el evento con
    /// el valor anterior en el log estructurado.
    /// </summary>
    Task<LedgerCellUpdateResultDto> UpdateLedgerCellAsync(
        int ledgerId,
        LedgerCellUpdateRequest request,
        CancellationToken cancellationToken = default,
        int? performedByUserId = null);
}
