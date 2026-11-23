namespace Ibr.Domain.Entities;

/// <summary>
/// Relación temporal entre una solicitud de Buk (<c>SolicitudID</c>) y el empleado/periodo del
/// staging, resuelta en el paso de mapeo del asistente de importación.
/// Tabla <c>Vacaciones_StgMapeoSolicitudes</c>.
/// </summary>
public class VacationStgMapeoSolicitud
{
    public int Id { get; set; }
    public int LoteId { get; set; }
    /// <summary>Identificador de la solicitud en Buk.</summary>
    public int SolicitudId { get; set; }
    public int? EmployeeId { get; set; }
    public string? Period { get; set; }
    /// <summary>Fila del Excel de staging que originó el mapeo, si aplica.</summary>
    public int? FilaExcel { get; set; }
    public DateTime CreatedAt { get; set; }

    public VacationStgLote? Lote { get; set; }
    public Employee? Employee { get; set; }
}
