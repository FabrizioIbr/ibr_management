namespace Ibr.Application.Vacations;

/// <summary>Un descuadre detectado entre la Capa 1 (Excel) y la Capa 3 (API) para un empleado.</summary>
public sealed record DescuadreRow(
    int EmployeeId,
    string? Nombre,
    decimal TomadasExcel,
    decimal TomadasApi,
    decimal Diferencia)
{
    /// <summary>Días que el Excel reporta de más que la API (positivo) o de menos (negativo).</summary>
    public string Sentido => Diferencia > 0 ? "Excel tiene de más" : "API tiene de más";
}

/// <summary>Resultado de la validación matemática en frío del "camino feliz".</summary>
public sealed record DescuadresReport(
    int LoteOrigen,
    DateOnly FechaCorte,
    int EmpleadosRevisados,
    int Cuadran,
    int Descuadran,
    IReadOnlyList<DescuadreRow> Descuadres);

/// <summary>Cuenta de líneas por concepto de la auditoría de 5 filtros.</summary>
public sealed record FiltroResumen(string TipoDescuadre, int Cuadran, int Descuadran);

/// <summary>Una línea de conciliación generada por la auditoría (C1 vs C3 vs C2, por empleado y año).</summary>
public sealed record ConciliacionFila(
    int EmployeeId,
    string? Nombre,
    string? Periodo,
    string TipoDescuadre,
    decimal? ValorExcel,
    decimal? ValorApi,
    decimal? ValorLocal,
    decimal Delta,
    string? Detalle);

/// <summary>Resultado de <c>AuditarDescuadresAsync</c> con los 5 filtros exactos.</summary>
public sealed record AuditoriaFiltrosReport(
    int LoteOrigen,
    DateOnly FechaCorte,
    int EmpleadosRevisados,
    int TotalClaves,
    int FilasInsertadas,
    IReadOnlyList<FiltroResumen> Resumen,
    IReadOnlyList<ConciliacionFila> Muestra);
