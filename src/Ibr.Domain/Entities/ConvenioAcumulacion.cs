namespace Ibr.Domain.Entities;

public class ConvenioAcumulacion
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public string PeriodoAcumulado { get; set; } = null!;
    public decimal DiasAcumulados { get; set; }
    public DateOnly FechaDocumento { get; set; }
    public bool DocumentoSubidoBuk { get; set; }
    public bool DocumentoFirmado { get; set; }
    public string Estado { get; set; } = "Activo";
    public DateTime CreatedAt { get; set; }

    public Employee Employee { get; set; } = null!;
}
