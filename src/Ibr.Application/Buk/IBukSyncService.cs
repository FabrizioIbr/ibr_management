namespace Ibr.Application.Buk;

/// <summary>
/// Sincroniza desde la API de Buk las tablas locales Areas, Cargos, Cargos_Areas,
/// Empleados y Usuarios.
/// La URL base y el token salen de la conexión indicada (<c>IntegrationConnections</c>):
/// la fila dice qué clave de configuración leer y el valor nunca se persiste ni se expone.
/// </summary>
public interface IBukSyncService
{
    /// <param name="connectionId">Conexión de Buk que se usa para esta sincronización.</param>
    Task<BukSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sincronización desde <c>GET employees</c> (todos los vínculos, incluidos los cesados).
    /// Los que Buk reporta inactivos/pendientes/con fecha de cese se inactivan y se les retira el acceso.
    /// Útil como corrida única de backfill o como endpoint manual. <paramref name="path"/> permite
    /// usar la ruta configurada en el endpoint (por defecto <c>employees</c>).
    /// </summary>
    Task<BukSyncResult> SyncHistoryAsync(
        int connectionId,
        CancellationToken cancellationToken = default,
        string? path = null);

    /// <summary>
    /// Importa solo los vínculos cuyo número de documento se indique. Consulta
    /// <c>GET employees?document_number=...</c> por cada documento, sin descargar el historial completo.
    /// </summary>
    Task<BukSyncResult> SyncHistoryByDocumentsAsync(
        int connectionId,
        IReadOnlyCollection<string> documentNumbers,
        CancellationToken cancellationToken = default);
}
