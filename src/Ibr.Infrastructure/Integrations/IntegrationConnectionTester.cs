using Ibr.Application.Integrations;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Integrations;

/// <summary>
/// Resuelve el secreto y hace un GET a la URL base de la conexión. Lo único que sale de aquí
/// es un booleano, un código HTTP y un mensaje: nunca el valor del secreto.
/// </summary>
internal sealed class IntegrationConnectionTester(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IConnectionSecretResolver secrets,
    IIntegrationClientFactory clients) : IIntegrationConnectionTester
{
    public async Task<ConnectionTestResult> TestAsync(int connectionId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var connection = await db.IntegrationConnections
            .AsNoTracking()
            .Where(candidate => candidate.ConnectionId == connectionId)
            .Select(candidate => new { candidate.ConnectionName, candidate.IsEnabled })
            .FirstOrDefaultAsync(cancellationToken);

        if (connection is null)
        {
            return new ConnectionTestResult(false, null, false, $"No existe la conexión #{connectionId}.");
        }

        var status = await secrets.GetStatusAsync(connectionId, cancellationToken);
        if (!status.IsConfigured)
        {
            return new ConnectionTestResult(
                false, null, false,
                $"Falta configurar la clave «{status.ConfigurationKey}». La conexión está registrada pero sin secreto.");
        }

        if (!connection.IsEnabled)
        {
            return new ConnectionTestResult(true, null, false, $"La conexión «{connection.ConnectionName}» está inhabilitada.");
        }

        try
        {
            using var client = await clients.CreateAsync(connectionId, cancellationToken);
            using var response = await client.GetAsync(string.Empty, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var code = (int)response.StatusCode;

            // Un 401/403 confirma que se llegó al proveedor pero la credencial no sirve.
            var ok = response.IsSuccessStatusCode;
            var message = ok
                ? $"El proveedor respondió HTTP {code}."
                : code is 401 or 403
                    ? $"El proveedor respondió HTTP {code}: la credencial de «{status.ConfigurationKey}» no es válida o no tiene permisos."
                    : $"El proveedor respondió HTTP {code}.";

            return new ConnectionTestResult(true, code, ok, message);
        }
        catch (MissingIntegrationSecretException exception)
        {
            // El mensaje nombra la clave, no el valor.
            return new ConnectionTestResult(false, null, false, exception.Message);
        }
        catch (HttpRequestException exception)
        {
            return new ConnectionTestResult(true, null, false, $"No se pudo conectar: {exception.Message}");
        }
        catch (TaskCanceledException)
        {
            return new ConnectionTestResult(true, null, false, "El proveedor no respondió antes del tiempo límite.");
        }
        catch (InvalidOperationException exception)
        {
            return new ConnectionTestResult(true, null, false, exception.Message);
        }
    }
}
