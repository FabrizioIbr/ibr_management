using Ibr.Application.Integrations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Ibr.Infrastructure.Integrations;

/// <summary>
/// La BD dice qué clave buscar; <see cref="IConfiguration"/> (appsettings, User Secrets,
/// Key Vault) tiene el valor. Aquí nunca se registra ni se devuelve el valor de un secreto.
/// </summary>
internal sealed class ConnectionSecretResolver(IDbContextFactory<IbrDbContext> dbContextFactory, IConfiguration configuration) : IConnectionSecretResolver
{
    public async Task<string> GetRequiredAsync(int connectionId, string? suffix = null, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var (name, key) = await KeyAsync(db, connectionId, suffix, cancellationToken);
        var value = configuration[key];

        return string.IsNullOrWhiteSpace(value)
            ? throw new MissingIntegrationSecretException(connectionId, name, key)
            : value;
    }

    public async Task<string?> FindAsync(int connectionId, string? suffix = null, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var (_, key) = await KeyAsync(db, connectionId, suffix, cancellationToken);
        var value = configuration[key];
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public async Task<ConnectionSecretStatus> GetStatusAsync(int connectionId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var (_, key) = await KeyAsync(db, connectionId, suffix: null, cancellationToken);
        return new ConnectionSecretStatus(connectionId, key, !string.IsNullOrWhiteSpace(configuration[key]));
    }

    public async Task<IReadOnlyDictionary<int, ConnectionSecretStatus>> GetAllStatusesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var connections = await db.IntegrationConnections
            .AsNoTracking()
            .Select(connection => new { connection.ConnectionId, connection.SecretKey, connection.AuthType })
            .ToListAsync(cancellationToken);

        return connections.ToDictionary(
            connection => connection.ConnectionId,
            connection =>
            {
                // Una conexión sin credencial no necesita secreto: se reporta configurada.
                if (connection.AuthType == IntegrationAuthType.None)
                {
                    return new ConnectionSecretStatus(connection.ConnectionId, "—", true);
                }

                var key = connection.SecretKey?.Trim() ?? string.Empty;
                return new ConnectionSecretStatus(
                    connection.ConnectionId,
                    key,
                    key.Length > 0 && !string.IsNullOrWhiteSpace(configuration[key]));
            });
    }

    private static async Task<(string Name, string Key)> KeyAsync(IbrDbContext db, int connectionId, string? suffix, CancellationToken cancellationToken)
    {
        var connection = await db.IntegrationConnections
            .AsNoTracking()
            .Where(candidate => candidate.ConnectionId == connectionId)
            .Select(candidate => new { candidate.ConnectionName, candidate.SecretKey })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"No existe la conexión de integración #{connectionId}.");

        var secretKey = connection.SecretKey?.Trim();
        if (string.IsNullOrWhiteSpace(secretKey))
        {
            throw new InvalidOperationException(
                $"La conexión «{connection.ConnectionName}» (#{connectionId}) no tiene clave de configuración. " +
                "Indícala en Gestión Maestros → Integraciones → Conexiones.");
        }

        return (connection.ConnectionName, Sibling(secretKey, suffix));
    }

    /// <summary>
    /// Sin sufijo, la clave tal cual. Con sufijo, reemplaza el último segmento:
    /// <c>Integrations:Gmail:Main:Token</c> + <c>ClientId</c> → <c>Integrations:Gmail:Main:ClientId</c>.
    /// </summary>
    private static string Sibling(string secretKey, string? suffix)
    {
        if (string.IsNullOrWhiteSpace(suffix)) return secretKey;

        var lastSeparator = secretKey.LastIndexOf(':');
        var parent = lastSeparator > 0 ? secretKey[..lastSeparator] : secretKey;
        return $"{parent}:{suffix.Trim()}";
    }
}
