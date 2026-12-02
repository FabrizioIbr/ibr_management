namespace Ibr.Domain.Entities;

/// <summary>
/// Capa 1 (Excel): fila CRUDO del reporte maestro de Buk. No se transforma ni se fusiona:
/// es el espejo exacto de una fila del Excel por DNI × Periodo × Tipo (Legales / Legales vencidas).
/// Tabla <c>Vacaciones_ReporteExcel</c>.
/// </summary>
public class VacationReporteExcel
{
    public int Id { get; set; }

    // --- Trazabilidad del lote de importación ---
    public int LoteId { get; set; }
    public DateOnly CutoffDate { get; set; }
    public string FileName { get; set; } = null!;
    /// <summary>Marca UTC en que se cargó la fila.</summary>
    public DateTime ImportedAt { get; set; }
    /// <summary>Número de fila del Excel (1 con cabecera) para poder auditar el origen.</summary>
    public int ExcelRow { get; set; }

    // --- Resolución del DNI contra Empleados ---
    /// <summary>Empleado al que se resolvió el DNI; null si ningún activo coincide.</summary>
    public int? EmployeeId { get; set; }
    /// <summary>DNI normalizado (sin ceros, espacios ni puntos) usado para el match.</summary>
    public string DocumentCanonical { get; set; } = null!;

    // --- Columnas crudas del Excel ---
    public string? DocumentType { get; set; }
    public string DocumentNumber { get; set; } = null!;
    public string? FichaCode { get; set; }
    public string? State { get; set; }
    public string? FullName { get; set; }
    public string? JobTitle { get; set; }
    public string? Area { get; set; }
    public string? CostCenter { get; set; }
    public DateOnly? HireDate { get; set; }
    public DateOnly? TerminationDate { get; set; }
    public string Period { get; set; } = null!;
    public DateOnly? PeriodStartDate { get; set; }
    public DateOnly? PeriodEndDate { get; set; }
    public DateOnly? MaxUseDate { get; set; }
    /// <summary>Tipo de la bolsa tal como viene en el Excel: <c>Legales</c> o <c>Legales vencidas</c>.</summary>
    public string BagType { get; set; } = null!;
    public decimal EarnedDays { get; set; }
    public decimal TakenDays { get; set; }
    public decimal CompensatedDays { get; set; }
    public decimal AdvancedDays { get; set; }
    public decimal ExpiredDays { get; set; }
    public decimal TruncatedDays { get; set; }
    public decimal PendingBalance { get; set; }

    public Employee? Employee { get; set; }
}
