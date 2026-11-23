namespace Ibr.Domain.Entities;

/// <summary>
/// Estado aplicado por la Base Maestra a un empleado (tabla <c>Vacaciones_MasterState</c>).
/// Hay como máximo una fila por empleado: la PK es <c>EmployeeID</c>.
/// </summary>
public class VacationMasterState
{
    /// <summary>Empleado al que se le aplicó el lote (<c>EmployeeID</c>).</summary>
    public int EmployeeId { get; set; }

    /// <summary>Lote del que proviene el estado aplicado (<c>LoteID</c>).</summary>
    public int BatchId { get; set; }

    /// <summary>Marca UTC en que se aplicó el lote al empleado (<c>AplicadoEl</c>).</summary>
    public DateTime AppliedAt { get; set; }

    public Employee Employee { get; set; } = null!;
    public VacationMasterSnapshot Batch { get; set; } = null!;
}
