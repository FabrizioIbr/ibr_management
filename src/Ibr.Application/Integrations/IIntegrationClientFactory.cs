namespace Ibr.Application.Integrations;

/// <summary>
/// Crea un <see cref="HttpClient"/> por conexión, con la <c>BaseUrl</c> y la autenticación de
/// <b>esa fila</b> de <c>IntegrationConnections</c>. No existe un token global: dos conexiones del
/// mismo proveedor con tokens distintos nunca comparten cliente.
/// </summary>
public interface IIntegrationClientFactory
{
    /// <exception cref="MissingIntegrationSecretException">La conexión no tiene su secreto configurado.</exception>
    /// <exception cref="InvalidOperationException">La conexión no existe, está inhabilitada o está mal configurada.</exception>
    Task<HttpClient> CreateAsync(int connectionId, CancellationToken cancellationToken = default);
}
