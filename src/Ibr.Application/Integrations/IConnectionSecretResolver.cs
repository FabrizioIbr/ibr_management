namespace Ibr.Application.Integrations;

/// <summary>
/// La clave de configuración de una conexión no tiene valor. El mensaje nombra la <b>clave</b>
/// buscada para poder configurarla; nunca incluye valores ni fragmentos de ellos.
/// </summary>
public sealed class MissingIntegrationSecretException(int connectionId, string connectionName, string configurationKey)
    : Exception($"La conexión «{connectionName}» (#{connectionId}) apunta a la clave de configuración " +
                $"«{configurationKey}», que no tiene valor. Configúrala con: " +
                $"dotnet user-secrets set \"{configurationKey}\" \"<valor>\" --project src/Ibr.Web/Ibr.Web.csproj")
{
    /// <summary>Clave que se buscó en <c>IConfiguration</c>. Es un nombre, no un secreto.</summary>
    public string ConfigurationKey { get; } = configurationKey;

    public int ConnectionId { get; } = connectionId;
}

/// <summary>Estado de configuración de una conexión, para la insignia de la pantalla. Nunca trae el valor.</summary>
public sealed record ConnectionSecretStatus(int ConnectionId, string ConfigurationKey, bool IsConfigured);

/// <summary>
/// Resuelve los secretos de una conexión: la fila de <c>IntegrationConnections</c> dice
/// <b>qué clave</b> buscar y <c>IConfiguration</c> (User Secrets, .env, Key Vault) tiene el valor.
/// Ningún método devuelve el valor en logs ni en respuestas HTTP.
/// </summary>
public interface IConnectionSecretResolver
{
    /// <summary>
    /// Valor del secreto de la conexión. <paramref name="suffix"/> resuelve un secreto hermano
    /// reemplazando el último segmento de la clave (ej. <c>ClientId</c> sobre
    /// <c>Integrations:Gmail:Main:Token</c> busca <c>Integrations:Gmail:Main:ClientId</c>).
    /// </summary>
    /// <exception cref="MissingIntegrationSecretException">La clave no tiene valor.</exception>
    Task<string> GetRequiredAsync(int connectionId, string? suffix = null, CancellationToken cancellationToken = default);

    /// <summary>Valor del secreto o <c>null</c> si la clave no está configurada.</summary>
    Task<string?> FindAsync(int connectionId, string? suffix = null, CancellationToken cancellationToken = default);

    /// <summary>Si la conexión tiene su secreto principal configurado. Para la insignia de la UI.</summary>
    Task<ConnectionSecretStatus> GetStatusAsync(int connectionId, CancellationToken cancellationToken = default);

    /// <summary>Estado de todas las conexiones, indexado por <c>ConnectionID</c>.</summary>
    Task<IReadOnlyDictionary<int, ConnectionSecretStatus>> GetAllStatusesAsync(CancellationToken cancellationToken = default);
}
