namespace Ibr.Domain.Entities;

public class VacationPlan
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public DateOnly FechaInicioPropuesta { get; set; }
    public DateOnly FechaFinPropuesta { get; set; }
    public decimal DiasPropuestos { get; set; }
    public string Estado { get; set; } = "Planificado";
    public string? Observaciones { get; set; }
    /// <summary>
    /// Desglose FIFO exacto del consumo en las cuatro bolsas, en JSON:
    /// <c>[{"Tipo":"Vencida","Dias":4},{"Tipo":"Disponible","Dias":3}]</c>.
    /// Lo escribe el motor al crear/ajustar el plan para que el Ledger Final (C4) sepa de qué
    /// bolsa restar cada día sin adivinar. Null solo en planes anteriores a la Opción A.
    /// </summary>
    public string? DesgloseBolsas { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? CreatedByEmail { get; set; }
    public int? CreatedByEmployeeId { get; set; }

    /// <summary>Borrado lógico: el plan deja de existir para el motor y la UI, pero se conserva para auditoría.</summary>
    public DateTime? DeletedAt { get; set; }
    public int? DeletedByEmployeeId { get; set; }
    public string? DeleteReason { get; set; }

    public Employee Employee { get; set; } = null!;
    public Employee? CreatedByEmployee { get; set; }
}
