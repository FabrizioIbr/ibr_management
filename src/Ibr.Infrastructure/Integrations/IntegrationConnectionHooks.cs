using Ibr.Application.Integrations;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Integrations;

internal sealed class IntegrationConnectionHooks(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    ISensitiveHeaders sensitiveHeaders,
    IOAuthTokenCache tokenCache) : IIntegrationConnectionHooks
{
    public async Task OnConnectionSavedAsync(int? connectionId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        // Se registran todos: al crear no se conoce el id, y así una fila anterior al despliegue queda cubierta.
        var headers = await db.IntegrationConnections
            .AsNoTracking()
            .Where(connection => connection.AuthHeaderName != null)
            .Select(connection => connection.AuthHeaderName!)
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (var header in headers)
        {
            sensitiveHeaders.Register(header);
        }

        if (connectionId is { } id)
        {
            tokenCache.Forget(id);
        }
    }
}
