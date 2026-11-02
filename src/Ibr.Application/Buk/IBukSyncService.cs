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
}
