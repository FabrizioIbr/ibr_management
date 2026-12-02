namespace Ibr.Domain.Entities;

public class AcuerdoCompra
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public string PeriodoComprado { get; set; } = null!;
    public decimal DiasComprados { get; set; }
    public decimal? MontoPagado { get; set; }
    public DateOnly FechaDocumento { get; set; }
    public bool DocumentoSubidoBuk { get; set; }
    public bool DocumentoFirmado { get; set; }
    public string Estado { get; set; } = "Aprobado";
    public DateTime CreatedAt { get; set; }

    public Employee Employee { get; set; } = null!;
}
