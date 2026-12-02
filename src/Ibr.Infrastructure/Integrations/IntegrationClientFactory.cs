using Ibr.Application.Integrations;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Integrations;

/// <summary>
/// Un <see cref="HttpClient"/> por conexión: toma <c>BaseUrl</c>, <c>AuthType</c> y
/// <c>AuthHeaderName</c> de esa fila y le aplica su credencial. El handler se comparte
/// (<see cref="ClientName"/>), pero la credencial es siempre por conexión.
/// </summary>
internal sealed class IntegrationClientFactory(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IHttpClientFactory httpClientFactory,
    ISensitiveHeaders sensitiveHeaders,
    IEnumerable<IIntegrationAuthenticator> authenticators) : IIntegrationClientFactory
{
    /// <summary>Registro con el pool de conexiones y el timeout; no lleva BaseAddress ni credenciales.</summary>
    public const string ClientName = "integrations";

    public async Task<HttpClient> CreateAsync(int connectionId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var connection = await db.IntegrationConnections
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.ConnectionId == connectionId, cancellationToken)
            ?? throw new InvalidOperationException($"No existe la conexión de integración #{connectionId}.");

        if (!connection.IsEnabled)
        {
            throw new InvalidOperationException($"La conexión «{connection.ConnectionName}» está inhabilitada.");
        }

        if (!Uri.TryCreate(NormalizeBase(connection.BaseUrl), UriKind.Absolute, out var baseAddress))
        {
            throw new InvalidOperationException(
                $"La conexión «{connection.ConnectionName}» tiene una URL base inválida: «{connection.BaseUrl}».");
        }

        var authenticator = authenticators.FirstOrDefault(candidate =>
                                string.Equals(candidate.AuthType, connection.AuthType, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException(
                                $"La conexión «{connection.ConnectionName}» usa un tipo de autenticación no soportado: «{connection.AuthType}».");

        // Red de seguridad: el header de esta conexión queda marcado como sensible antes del
        // primer request, aunque nadie haya guardado la conexión en esta ejecución.
        sensitiveHeaders.Register(connection.AuthHeaderName);

        var client = httpClientFactory.CreateClient(ClientName);
        client.BaseAddress = baseAddress;
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");

        try
        {
            await authenticator.ApplyAsync(client, connection, cancellationToken);
        }
        catch
        {
            client.Dispose();
            throw;
        }

        return client;
    }

    /// <summary>La barra final importa: sin ella, <see cref="Uri"/> descarta el último segmento de la ruta base.</summary>
    private static string NormalizeBase(string? baseUrl) =>
        string.IsNullOrWhiteSpace(baseUrl) ? string.Empty : baseUrl.Trim().TrimEnd('/') + "/";
}
