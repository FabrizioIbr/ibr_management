namespace Ibr.Domain.Entities;

/// <summary>
/// Borrador de asignación de una solicitud a un periodo/bolsa. Se persiste para retomar el trabajo,
/// pero NO afecta saldos ni crea movimientos: solo se materializa al confirmar (paso posterior).
/// Tabla <c>Vacaciones_AsignacionBorrador</c>.
/// </summary>
public class VacationAssignmentDraft
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public int VacationId { get; set; }
    public string? Period { get; set; }

    /// <summary>Ver <see cref="VacationMovementBag"/>.</summary>
    public string Bag { get; set; } = null!;

    public bool EsAcumulada { get; set; }
    public decimal Days { get; set; }
    public string Author { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public Employee Employee { get; set; } = null!;
    public VacationRequest Request { get; set; } = null!;
}
