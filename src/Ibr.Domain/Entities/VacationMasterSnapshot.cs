namespace Ibr.Domain.Entities;

/// <summary>
/// Cabecera de una importación de la Base Maestra (tabla <c>Vacaciones_MasterSnapshot</c>).
/// Cada fila identifica el archivo y el corte que se inyectó en el motor de vacaciones.
/// </summary>
public class VacationMasterSnapshot
{
    /// <summary>Correlativo del lote (<c>LoteID</c>), generado por la base de datos.</summary>
    public int BatchId { get; set; }

    /// <summary>Fecha de corte del archivo maestro (<c>FechaCorte</c>).</summary>
    public DateTime CutoffDate { get; set; }

    /// <summary>Nombre del archivo Excel importado (<c>NombreArchivo</c>).</summary>
    public string FileName { get; set; } = null!;

    /// <summary>Marca UTC en que se cargó el lote (<c>ImportadoEl</c>).</summary>
    public DateTime ImportedAt { get; set; }

    public ICollection<VacationMasterState> States { get; set; } = new List<VacationMasterState>();
}
