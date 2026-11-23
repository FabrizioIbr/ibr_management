namespace Ibr.Domain.Entities;

/// <summary>Periodo laboral cerrado de un empleado (historial de reingresos).</summary>
public class EmployeePeriod
{
    public int PeriodId { get; set; }

    public int EmployeeId { get; set; }

    /// <summary>Fecha de ingreso del periodo que terminó.</summary>
    public DateOnly? PreviousHireDate { get; set; }

    /// <summary>Fecha de cese del periodo anterior.</summary>
    public DateOnly? TerminationDate { get; set; }
}
