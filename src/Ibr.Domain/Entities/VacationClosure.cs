namespace Ibr.Domain.Entities;

/// <summary>
/// Cierre de saldo de un empleado en una fecha de corte (cese, fin de periodo o regularización).
/// Tabla <c>Vacaciones_Cierres</c>.
/// </summary>
public class VacationClosure
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }

    /// <summary>Periodo laboral cerrado en <c>EmpleadoPeriodos</c>, si aplica (reingresos).</summary>
    public int? EmployeePeriodId { get; set; }

    public string? Period { get; set; }
    public DateOnly CutoffDate { get; set; }

    public decimal EarnedDays { get; set; }
    public decimal TakenDays { get; set; }
    public decimal CompensatedDays { get; set; }
    public decimal ClosingBalance { get; set; }

    /// <summary>Asiento de cierre en el libro, si se registró uno.</summary>
    public int? MovementId { get; set; }

    public string? ClosedBy { get; set; }
    public DateTime ClosedAt { get; set; }

    public Employee Employee { get; set; } = null!;
    public VacationMovement? Movement { get; set; }
}
