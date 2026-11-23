namespace Ibr.Domain.Entities;

public class VacationRequest
{
    public int VacationId { get; set; }
    public int EmployeeId { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public decimal CalendarDays { get; set; }
    public decimal WorkingDays { get; set; }
    public string Status { get; set; } = null!;
    public int? VacationTypeId { get; set; }
    /// <summary>Tipo real de Buk: <c>legales</c>, <c>legales_vencidas</c>, <c>dias_administrativos</c>…</summary>
    public string? VacationTypeCode { get; set; }
    public DateTime? RequestedAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime? CreatedAt { get; set; }
    public bool? RequiereAuditoria { get; set; }
    public DateTime? FechaDeteccionAnulacion { get; set; }

    public Employee Employee { get; set; } = null!;
}
