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

    /// <summary>Empresa del periodo cerrado (snapshot).</summary>
    public int? CompanyID { get; set; }

    /// <summary>Expediente que cierra este periodo (opcional).</summary>
    public int? CesadoProcesoID { get; set; }

    /// <summary>Clave legible del vínculo: BUK:{EmployeeID}:{FechaIngreso}.</summary>
    public string? VinculoLaboralId { get; set; }

    public string? MotivoCese { get; set; }
    public DateTime CreadoEl { get; set; }

    public Company? Company { get; set; }
    public CesadoProceso? CesadoProceso { get; set; }
}
