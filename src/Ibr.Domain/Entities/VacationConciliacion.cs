namespace Ibr.Domain.Entities;

/// <summary>
/// Auditoría: discrepancia detectada al cruzar C1 (Excel) vs C3 (API) vs C2 (Convenios/Compras).
/// Una fila por empleado, periodo y concepto. Tabla <c>Vacaciones_Conciliacion</c>.
/// </summary>
public class VacationConciliacion
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public int? LoteId { get; set; }
    public string? Period { get; set; }
    /// <summary>Bolsa del Excel: <c>Legales</c> o <c>Legales vencidas</c>.</summary>
    public string? BagType { get; set; }
    /// <summary>Concepto comparado: Ganadas/Tomadas/Compensadas/Adelantadas/Vencidas/Truncas/Saldo.</summary>
    public string Concept { get; set; } = null!;

    public decimal? DaysC1 { get; set; }
    public decimal? DaysC3 { get; set; }
    public decimal? DaysC2 { get; set; }
    public decimal? Delta { get; set; }

    /// <summary>Estado de la línea: <c>pendiente</c>, <c>conciliado</c> o <c>manual</c>.</summary>
    public string Status { get; set; } = VacationConciliationStatus.Pending;
    public string? Detail { get; set; }
    /// <summary>Marca UTC de la detección.</summary>
    public DateTime Date { get; set; }
    /// <summary>Evidencia JSON de la importación: lote, valor anterior y valor nuevo.</summary>
    public string? EvidenceJson { get; set; }

    public Employee Employee { get; set; } = null!;
}

/// <summary>Valores de <c>Vacaciones_Conciliacion.Estado</c>.</summary>
public static class VacationConciliationStatus
{
    public const string Pending = "pendiente";
    public const string Reconciled = "conciliado";
    public const string Manual = "manual";
}
