namespace Ibr.Domain.Entities;

/// <summary>
/// Fila cruda del Excel subido al asistente de importación. Espejo de las columnas de
/// <c>Vacaciones_ReporteExcel</c> (Capa 1) más el lote temporal y el número de fila.
/// Tabla <c>Vacaciones_StgReporteExcel</c>.
/// </summary>
public class VacationStgReporteExcel
{
    public int Id { get; set; }

    public int LoteId { get; set; }
    /// <summary>Número de fila del Excel (1 con cabecera) para auditar el origen.</summary>
    public int FilaExcel { get; set; }

    /// <summary>Empleado resuelto por DNI; null si ningún activo coincide.</summary>
    public int? EmployeeId { get; set; }
    public string DocumentCanonical { get; set; } = null!;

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
    /// <summary>Tipo de bolsa tal como viene en el Excel: <c>Legales</c> o <c>Legales vencidas</c>.</summary>
    public string BagType { get; set; } = null!;
    public decimal EarnedDays { get; set; }
    public decimal TakenDays { get; set; }
    public decimal CompensatedDays { get; set; }
    public decimal AdvancedDays { get; set; }
    public decimal ExpiredDays { get; set; }
    public decimal TruncatedDays { get; set; }
    public decimal PendingBalance { get; set; }

    /// <summary>Estado de validación de la fila: <c>Ok</c>, <c>Error_Compra</c> o <c>Error_Solicitud</c>.</summary>
    public string ValidationStatus { get; set; } = VacationStgValidationStatus.Ok;
    public string? ValidationDetail { get; set; }
    /// <summary>True si el usuario convirtió esta fila de Legales vencidas a Legales_Acumuladas.</summary>
    public bool IsAccumulatedConverted { get; set; }
    /// <summary>Días acumulados resultantes de la conversión (0 si no se convirtió).</summary>
    public decimal AccumulatedDays { get; set; }

    public VacationStgLote? Lote { get; set; }
    public Employee? Employee { get; set; }
}

/// <summary>Valores de <c>Vacaciones_StgReporteExcel.EstadoValidacion</c>.</summary>
public static class VacationStgValidationStatus
{
    public const string Ok = "Ok";
    public const string ErrorCompra = "Error_Compra";
    public const string ErrorSolicitud = "Error_Solicitud";
}
