namespace Ibr.Application.Integrations;

/// <summary>
/// Lo que hay que hacer cuando se guarda una conexión desde la pantalla de administración:
/// su <c>AuthHeaderName</c> pasa a ser un header a redactar y su access token cacheado
/// deja de servir, porque sus secretos pueden haber cambiado.
/// </summary>
public interface IIntegrationConnectionHooks
{
    /// <param name="connectionId">Conexión editada; <c>null</c> cuando se acaba de crear y no se conoce su id.</param>
    Task OnConnectionSavedAsync(int? connectionId, CancellationToken cancellationToken = default);
}
