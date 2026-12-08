namespace Ibr.Domain.Entities;

/// <summary>
/// Atribución funcional de días a un bloque 7-8-15 para una solicitud, planificación o compra.
/// La tabla es temporal; el historial y el RowVersion los administra SQL Server.
/// </summary>
public class VacationFractionationAttributionRecord
{
    public long AttributionId { get; set; }
    public int EmployeeId { get; set; }
    public string VinculoLaboralId { get; set; } = null!;
    public string EarningPeriodId { get; set; } = null!;
    public string OriginType { get; set; } = null!;
    public int OriginId { get; set; }
    public string Block { get; set; } = null!;
    public decimal Days { get; set; }
    public string Attribution { get; set; } = null!;
    public string? EvidenceJson { get; set; }
    public DateTime CreatedAt { get; set; }
    public int? CreatedByEmployeeId { get; set; }
    public string? CreatedByEmail { get; set; }
    public DateTime? ModifiedAt { get; set; }
    public int? ModifiedByEmployeeId { get; set; }
    public string? ModifiedByEmail { get; set; }
    public byte[] RowVersion { get; set; } = [];

    public VacationFractionationPolicyRecord Policy { get; set; } = null!;
}
