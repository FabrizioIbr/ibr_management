using Ibr.Application.Maestros;

namespace Ibr.Application.Remuneraciones;

/// <summary>
/// Convenios de acumulación y acuerdos de compra del portal Remuneraciones.
/// Sobrescriben la lógica FIFO del motor de vacaciones con la realidad legal de la empresa.
/// </summary>
public interface IRemuneracionesService
{
    Task<IReadOnlyList<ConvenioAcumulacionDto>> GetConveniosAsync(CancellationToken cancellationToken = default);

    /// <summary>Convenios de un colaborador concreto (pestaña Gestión Local).</summary>
    Task<IReadOnlyList<ConvenioAcumulacionDto>> GetConveniosAsync(int employeeId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AcuerdoCompraDto>> GetAcuerdosAsync(CancellationToken cancellationToken = default);

    /// <summary>Compras de un colaborador concreto (pestaña Gestión Local).</summary>
    Task<IReadOnlyList<AcuerdoCompraDto>> GetAcuerdosAsync(int employeeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Busca empleados en <c>Empleados</c> por nombre completo o número de documento.
    /// Devuelve una lista acotada para el autocompletado del formulario.
    /// </summary>
    Task<IReadOnlyList<EmpleadoDocumentoDto>> SearchEmployeesAsync(string term, CancellationToken cancellationToken = default);

    Task<SaveResult> SaveConvenioAsync(ConvenioAcumulacionInput input, CancellationToken cancellationToken = default);

    Task<SaveResult> SaveAcuerdoAsync(AcuerdoCompraInput input, CancellationToken cancellationToken = default);

    Task<SaveResult> DeleteConvenioAsync(int id, CancellationToken cancellationToken = default);

    Task<SaveResult> DeleteAcuerdoAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Previsualiza una compra sin escribir: derechos, goces, comprados, acumulados, saldo actual y
    /// proyectado, conflictos de planificación y elegibilidad. Reutiliza las reglas de confirmación.
    /// </summary>
    Task<RemuneracionSimulacionDto> SimularAcuerdoAsync(
        AcuerdoCompraInput input,
        CancellationToken cancellationToken = default);

    /// <summary>Previsualiza un convenio sin escribir. El convenio no reduce el saldo.</summary>
    Task<RemuneracionSimulacionDto> SimularConvenioAsync(
        ConvenioAcumulacionInput input,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Diagnóstico histórico de compras/compensaciones/acumulaciones y sus representaciones
    /// (Opening:Suspense, C4Evidence:Neto). No aplica ajustes.
    /// </summary>
    Task<IReadOnlyList<OperacionHistoricaDiagnosticoDto>> GetDiagnosticoHistoricoAsync(
        int employeeId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Simula la reimputación de un asiento histórico a un período. No escribe ni crea movimientos;
    /// informa si preserva el saldo global y qué revisiones exige.
    /// </summary>
    Task<ConciliacionHistoricaSimulacionDto> SimularConciliacionHistoricaAsync(
        ConciliacionHistoricaInput input,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Inventario consolidado de compras, ventas y acumulaciones históricas de los Excel maestros,
    /// contrastado con Ledger, movimientos y tablas documentales. Solo lectura.
    /// </summary>
    Task<ConciliacionHistoricaInventarioDto> GetInventarioHistoricoAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Propuesta de incorporación histórica sin persistir nada. Repetirla produce el mismo
    /// resultado y los registros ya contabilizados tienen impacto contable cero.
    /// </summary>
    Task<ConciliacionHistoricaInventarioDto> SimularIncorporacionHistoricaAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Variante del inventario histórico enfocada en la propuesta de incorporación (misma salida,
    /// sin persistir). Se conserva el nombre histórico del método.
    /// </summary>
    Task<ConciliacionHistoricaInventarioDto> SimularConciliacionHistoricaAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>Contrato del inventario histórico de compras y acumulaciones (solo lectura).</summary>
public interface IVacationHistoricalConciliationService
{
    Task<ConciliacionHistoricaInventarioDto> BuildAsync(bool simulation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Incorpora evidencia histórica validada. Es transaccional, idempotente y no genera
    /// movimientos ni reproyecta el Ledger.
    /// </summary>
    Task<ConciliacionHistoricaIncorporacionResultDto> IncorporateAsync(
        ConciliacionHistoricaIncorporacionInput input,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Completa la documentación de un histórico ya incorporado sin crear movimientos.
    /// </summary>
    Task<ConciliacionHistoricaIncorporacionResultDto> DocumentAsync(
        ConciliacionHistoricaDocumentoInput input,
        CancellationToken cancellationToken = default);
}
