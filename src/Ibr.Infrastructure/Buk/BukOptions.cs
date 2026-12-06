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

    /// <summary>Dominios aceptados para el correo corporativo del empleado.</summary>
    public string[] CorporateEmailDomains { get; set; } = ["ibr.com.pe"];

    /// <summary>Texto que identifica áreas excluidas del catálogo local.</summary>
    public string ExcludedAreaMarker { get; set; } = "ELIMINAR";

    /// <summary>Pausa entre consultas individuales de detalle de empleados.</summary>
    public int EmployeeDetailDelayMilliseconds { get; set; } = 200;

    /// <summary>
    /// Empleados procesados en paralelo por la pasada de vacaciones (cada uno con su DbContext).
    /// Limitar si Buk responde 429 incluso con el rate limiter por debajo de su tope real.
    /// </summary>
    public int MaxDegreeOfParallelism { get; set; } = 5;

    /// <summary>
    /// Peticiones por segundo permitidas a Buk (token bucket compartido por el pipeline HTTP).
    /// Sustituye las pausas fijas entre llamadas: solo se espera cuando se agota la bolsa.
    /// Ajustar al rate limit real de Buk (documentación o soporte).
    /// </summary>
    public int RequestsPerSecond { get; set; } = 10;

    /// <summary>
    /// Umbral histórico de ausencias consecutivas en <c>employees/active</c>. Se conserva por
    /// compatibilidad de configuración: la etapa de detección ya no inactiva por este umbral; la
    /// clasificación se resuelve con el detalle por <c>EmployeeID</c> y la conciliación por documento.
    /// </summary>
    public int MissingSyncsBeforeInactive { get; set; } = 3;

    /// <summary>
    /// Circuit breaker de la detección: si la proporción de vínculos activos ausentes del payload
    /// supera este valor (0.05 = 5 %), no se clasifican los inexistentes inciertos en esa corrida.
    /// </summary>
    public double MaxMissingRatio { get; set; } = 0.05;

    /// <summary>
    /// Meses de antigüedad (según <c>RequestedAt</c>) que se consideran relevantes en el cron.
    /// Las solicitudes con goce futuro o locales pendientes/en auditoría se siguen vigilando
    /// aunque hayan sido solicitadas antes de esta ventana.
    /// </summary>
    public int VacationRequestLookbackMonths { get; set; } = 3;
}
