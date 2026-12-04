namespace Ibr.Domain.Entities;

/// <summary>
/// Capa 4 (Final): espejo completo del Excel maestro. Una fila por empleado × Periodo × Tipo
/// con todas las columnas del reporte, listo para que el frontend lo lea sin transformaciones.
/// En el "camino feliz" se copia tal cual desde <c>Vacaciones_ReporteExcel</c> (C1); las bolsas
/// <c>Legales_Acumuladas</c> (C2) y la conciliación con la API (C3) se añaden en fases posteriores.
/// Tabla <c>Vacaciones_LedgerFinal</c>.
/// </summary>
public class VacationLedgerFinal
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }

    /// <summary>Etiqueta del periodo tal como viene en el Excel, ej. <c>2024-2025</c>.</summary>
    public string Period { get; set; } = null!;
    public DateOnly? PeriodStartDate { get; set; }
    public DateOnly? PeriodEndDate { get; set; }
    public DateOnly? MaxUseDate { get; set; }

    /// <summary>Bolsa: <c>Legales</c>, <c>Legales_Vencidas</c> o <c>Legales_Acumuladas</c>.</summary>
    public string BagType { get; set; } = VacationLedgerCategory.Legales;

    public decimal EarnedDays { get; set; }
    public decimal TakenDays { get; set; }
    public decimal CompensatedDays { get; set; }
    public decimal AdvancedDays { get; set; }
    public decimal ExpiredDays { get; set; }
    public decimal TruncatedDays { get; set; }
    public decimal AccumulatedDays { get; set; }
    public decimal PendingBalance { get; set; }

    /// <summary>Lote de C1 del que proviene esta fila (trazabilidad de la versión).</summary>
    public int? SourceLoteId { get; set; }
    /// <summary>Marca UTC del cálculo.</summary>
    public DateTime CalculatedAt { get; set; }

    /// <summary>True si es la versión vigente; las publicaciones anteriores quedan en histórico (false).</summary>
    public bool IsCurrent { get; set; } = true;

    public string? VinculoLaboralId { get; set; }
    public string? EarningPeriodId { get; set; }
    public int? OpeningRunId { get; set; }
    public decimal ReservasAprobadas { get; set; }
    public decimal SuspenseDays { get; set; }
    public string? Confidence { get; set; }

    public Employee Employee { get; set; } = null!;
}

/// <summary>Valores de <c>Vacaciones_LedgerFinal.Tipo</c> y normalización desde el Excel.</summary>
public static class VacationLedgerCategory
{
    public const string Legales = "Legales";
    public const string LegalesVencidas = "Legales_Vencidas";
    public const string LegalesAcumuladas = "Legales_Acumuladas";

    /// <summary>
    /// Traduce el <c>Tipo</c> crudo del Excel (<c>Legales</c> / <c>Legales vencidas</c>) a la
    /// categoría normalizada del ledger. Cualquier fila que mencione "vencida" es Legales_Vencidas.
    /// </summary>
    public static string FromExcelTipo(string? excelTipo) =>
        !string.IsNullOrWhiteSpace(excelTipo)
        && excelTipo.Contains("VENCIDA", StringComparison.OrdinalIgnoreCase)
            ? LegalesVencidas
            : Legales;
}

/// <summary>
/// Regla C4: el <c>SaldoPendiente</c> es la suma exacta de las columnas de la bolsa, nunca el
/// número que trajo el Excel. Se recalcula cada vez que cambia alguna de ellas.
/// <c>Adelantadas</c> NO se resta: es el mismo consumo físico que <c>Tomadas</c> (el Excel solo la
/// separa para el cálculo de la bolsa trunca) y restarla otra vez descuadra el saldo.
/// </summary>
public static class VacationLedgerDates
{
    /// <summary>
    /// Fecha base del periodo. En la bolsa <c>Legales_Vencidas</c> el Excel deja
    /// <c>FinPeriodo</c> vacío y usa <c>InicioPeriodo</c> como fin del periodo original.
    /// </summary>
    public static DateOnly? PeriodEnd(VacationLedgerFinal row) =>
        row.PeriodEndDate
        ?? (row.BagType == VacationLedgerCategory.LegalesVencidas ? row.PeriodStartDate : null);

    /// <summary>
    /// Regla del negocio: el máximo goce es el fin del periodo + 1 año. Solo se usa como
    /// respaldo cuando el origen no trae <c>MaximoGoce</c>.
    /// </summary>
    public static DateOnly? DefaultMaxUseDate(VacationLedgerFinal row) =>
        PeriodEnd(row)?.AddYears(1);

    public static DateOnly? DefaultMaxUseDate(DateOnly? periodEnd, DateOnly? periodStart, string bagType) =>
        (periodEnd
         ?? (bagType == VacationLedgerCategory.LegalesVencidas ? periodStart : null))
        ?.AddYears(1);

    /// <summary>Completa <c>MaximoGoce</c> cuando la fila no lo trae y hay fecha de periodo.</summary>
    public static void EnsureMaxUseDate(VacationLedgerFinal row) =>
        row.MaxUseDate ??= DefaultMaxUseDate(row);
}

public static class VacationLedgerBalance
{
    /// <summary>Legales: (Ganadas − Tomadas − Compensadas − Vencidas) + Truncas.</summary>
    public static decimal PendingBalanceOfLegales(VacationLedgerFinal row) =>
        row.EarnedDays - row.TakenDays - row.CompensatedDays - row.ExpiredDays + row.TruncatedDays;

    /// <summary>Legales_Vencidas: (Ganadas − Tomadas − Compensadas) + Acumuladas.</summary>
    public static decimal PendingBalanceOfVencidas(VacationLedgerFinal row) =>
        row.EarnedDays - row.TakenDays - row.CompensatedDays + row.AccumulatedDays;

    /// <summary>Aplica la fórmula que corresponde según la bolsa de la fila.</summary>
    public static void Recalculate(VacationLedgerFinal row)
    {
        row.PendingBalance = row.BagType switch
        {
            VacationLedgerCategory.Legales => PendingBalanceOfLegales(row),
            VacationLedgerCategory.LegalesVencidas => PendingBalanceOfVencidas(row),
            // Legales_Acumuladas conserva el saldo reportado en el Excel (no se recalcula).
            _ => row.PendingBalance,
        };
    }
}
