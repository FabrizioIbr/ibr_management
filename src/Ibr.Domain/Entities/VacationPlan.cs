namespace Ibr.Domain.Entities;

public class VacationPlan
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public DateOnly FechaInicioPropuesta { get; set; }
    public DateOnly FechaFinPropuesta { get; set; }
    public decimal DiasPropuestos { get; set; }
    public string Estado { get; set; } = "Planificado";

    /// <summary>
    /// Origen explícito: Aprobador, BukEspejo o BukIncorporado. No se debe inferir solo desde
    /// Observaciones; la migración 69 completa los registros históricos.
    /// </summary>
    public string Origen { get; set; } = VacationPlanOrigin.Aprobador;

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

    /// <summary>Agrupador de tramos de un mismo plan conciliado.</summary>
    public string? ConnectId { get; set; }

    /// <summary>Solicitud Buk vinculada; null para planes locales sin conciliar.</summary>
    public int? SolicitudId { get; set; }

    public VacationRequest? Solicitud { get; set; }

    public Employee Employee { get; set; } = null!;
    public Employee? CreatedByEmployee { get; set; }
}
