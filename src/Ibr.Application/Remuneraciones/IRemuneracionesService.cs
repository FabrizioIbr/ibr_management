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
}
