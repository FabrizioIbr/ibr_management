namespace Ibr.Application.Remuneraciones;

/// <summary>Convenio físico de acumulación de días (tabla <c>Convenios_Acumulacion</c>).</summary>
public sealed record ConvenioAcumulacionDto(
    int Id,
    int EmployeeId,
    string? NumeroDocumento,
    string NombreCompleto,
    string PeriodoAcumulado,
    decimal DiasAcumulados,
    DateOnly? FechaDocumento,
    bool DocumentoSubidoBuk,
    bool DocumentoFirmado,
    string Estado);

/// <summary>Acuerdo de compra de días (tabla <c>Acuerdos_Compra</c>).</summary>
public sealed record AcuerdoCompraDto(
    int Id,
    int EmployeeId,
    string? NumeroDocumento,
    string NombreCompleto,
    string PeriodoComprado,
    decimal DiasComprados,
    decimal? MontoPagado,
    DateOnly? FechaDocumento,
    bool DocumentoSubidoBuk,
    bool DocumentoFirmado,
    string Estado);

/// <summary>Empleado encontrado por documento, para autocompletar el nombre en el formulario.</summary>
public sealed record EmpleadoDocumentoDto(int EmployeeId, string NombreCompleto, string? NumeroDocumento);

/// <summary>Datos que se guardan al crear o editar un convenio de acumulación.</summary>
public sealed record ConvenioAcumulacionInput(
    int? Id,
    int EmployeeId,
    string PeriodoAcumulado,
    decimal DiasAcumulados,
    DateOnly FechaDocumento,
    bool DocumentoSubidoBuk,
    bool DocumentoFirmado,
    string Estado);

/// <summary>Datos que se guardan al crear o editar un acuerdo de compra.</summary>
public sealed record AcuerdoCompraInput(
    int? Id,
    int EmployeeId,
    string PeriodoComprado,
    decimal DiasComprados,
    decimal? MontoPagado,
    DateOnly FechaDocumento,
    bool DocumentoSubidoBuk,
    bool DocumentoFirmado,
    string Estado);

/// <summary>Estados admitidos por la columna <c>Estado</c> de cada tabla.</summary>
public static class EstadosRemuneracion
{
    public static readonly IReadOnlyList<string> Convenio = ["Activo", "Usado", "Anulado"];

    public static readonly IReadOnlyList<string> Compra = ["Aprobado", "Pagado", "Anulado"];
}

/// <summary>
/// Periodos del formulario: ventana móvil de 5 años. Para 2026 devuelve
/// 2023-2024 … 2027-2028; en 2028 devuelve 2025-2026 … 2029-2030.
/// </summary>
public static class PeriodosRemuneracion
{
    public const int AniosDeVentana = 5;

    public static IReadOnlyList<string> VentanaMovil(int anioActual)
    {
        var primerAnio = anioActual - 3;
        return Enumerable.Range(primerAnio, AniosDeVentana)
            .Select(anio => $"{anio}-{anio + 1}")
            .ToList();
    }
}



