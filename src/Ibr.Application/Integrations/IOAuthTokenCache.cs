namespace Ibr.Application.Integrations;

/// <summary>Access token vigente y cuándo deja de servir.</summary>
public sealed record OAuthToken(string AccessToken, DateTimeOffset ExpiresAt);

/// <summary>
/// Cache en memoria de access tokens por conexión. Serializa la renovación: varios requests
/// concurrentes de la misma conexión producen <b>una sola</b> llamada al proveedor.
/// El valor nunca se persiste ni se registra.
/// </summary>
public interface IOAuthTokenCache
{
    /// <summary>
    /// Devuelve el token cacheado si está vigente; si no, ejecuta <paramref name="renew"/> bajo
    /// un candado por <paramref name="connectionId"/> y guarda el resultado.
    /// </summary>
    Task<string> GetOrRenewAsync(
        int connectionId,
        Func<CancellationToken, Task<OAuthToken>> renew,
        CancellationToken cancellationToken = default);

    /// <summary>Olvida el token de una conexión: se llama al guardar la conexión, porque sus secretos pueden haber cambiado.</summary>
    void Forget(int connectionId);
}
