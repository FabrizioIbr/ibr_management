namespace Ibr.Domain.Entities;

/// <summary>
/// Política 7-8-15 adoptada explícitamente para un vínculo y período. Es metadato funcional:
/// no crea movimientos contables ni modifica el Ledger. La tabla productiva es temporal y su
/// historial lo administra SQL Server; no se expone como entidad editable.
/// </summary>
public class VacationFractionationPolicyRecord
{
    public int EmployeeId { get; set; }
    public string VinculoLaboralId { get; set; } = null!;
    public string EarningPeriodId { get; set; } = null!;
    public string Policy { get; set; } = null!;
    public string PolicyVersion { get; set; } = null!;
    public decimal? SpecialEntitlement { get; set; }
    public DateTime AdoptedAt { get; set; }
    public string Reason { get; set; } = null!;
    public string Origin { get; set; } = null!;
    public int? ResponsibleEmployeeId { get; set; }
    public string? ResponsibleEmail { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ModifiedAt { get; set; }
    public int? ModifiedByEmployeeId { get; set; }
    public string? ModifiedByEmail { get; set; }
    public byte[] RowVersion { get; set; } = [];

    public Employee Employee { get; set; } = null!;
    public ICollection<VacationFractionationAttributionRecord> Attributions { get; set; } = [];
}
