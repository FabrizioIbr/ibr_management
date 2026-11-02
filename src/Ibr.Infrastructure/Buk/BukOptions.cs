namespace Ibr.Infrastructure.Buk;

/// <summary>
/// Comportamiento del cliente de Buk (paginación, pausas, reintentos y mapeo de empresa).
/// <b>Aquí no hay URL ni token</b>: eso vive en la fila de <c>IntegrationConnections</c> que se
/// está ejecutando, y el token se resuelve por el nombre de su clave de configuración.
/// </summary>
public sealed class BukOptions
{
    public const string SectionName = "Buk";

    /// <summary>Tamaño de página entre 25 y 100. Buk usa 25 por defecto.</summary>
    public int PageSize { get; set; } = 100;

    /// <summary>Empresa de Buk que se importa como IBR Perú.</summary>
    public int CompanyId { get; set; } = 2;

    /// <summary>Texto que identifica áreas excluidas del catálogo local.</summary>
    public string ExcludedAreaMarker { get; set; } = "ELIMINAR";

    /// <summary>Pausa entre consultas individuales de detalle de empleados.</summary>
    public int EmployeeDetailDelayMilliseconds { get; set; } = 200;

    /// <summary>Máximo de reintentos para 429 y errores 5xx al consultar empleados.</summary>
    public int EmployeeDetailMaxRetries { get; set; } = 3;

    /// <summary>Pausa entre llamadas paginadas a Buk.</summary>
    public int RequestDelayMilliseconds { get; set; } = 200;
}
