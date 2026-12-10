using System.Collections.ObjectModel;
using System.Globalization;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Caché del catálogo de definiciones vacacionales. Guarda una fotografía inmutable y devuelve
/// copias desacopladas. Un contador de versión evita que una lectura en vuelo repueble la caché
/// con datos anteriores a una invalidación. El TTL es solo una red de seguridad.
/// </summary>
internal sealed class VacationDefinitionCache : IVacationDefinitionCache
{
    private const string CacheKey = "vacations:definitions:v1";
    private readonly IMemoryCache _cache;
    private readonly IDbContextFactory<IbrDbContext> _dbFactory;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private readonly bool _enabled;
    private readonly TimeSpan _ttl;
    private long _version;

    public VacationDefinitionCache(
        IMemoryCache cache,
        IDbContextFactory<IbrDbContext> dbFactory,
        IConfiguration configuration)
    {
        _cache = cache;
        _dbFactory = dbFactory;

        var rawEnabled = configuration["Vacations:DefinitionsCache:Enabled"];
        _enabled = !(string.Equals(rawEnabled, "false", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(rawEnabled, "0", StringComparison.Ordinal));

        var rawMinutes = configuration["Vacations:DefinitionsCache:Minutes"];
        var minutes = int.TryParse(rawMinutes, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 30;
        _ttl = TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 1440));
    }

    public async Task<IReadOnlyDictionary<int, VacationDefinition>> GetAsync(CancellationToken cancellationToken = default)
    {
        if (!_enabled)
        {
            return ToDefinitions(await LoadAsync(cancellationToken));
        }

        if (TryGetCached(out var cached))
        {
            return ToDefinitions(cached);
        }

        // Evita cargas simultáneas redundantes; la comprobación se repite dentro del lock.
        await _loadLock.WaitAsync(cancellationToken);
        try
        {
            if (TryGetCached(out cached))
            {
                return ToDefinitions(cached);
            }

            var version = Interlocked.Read(ref _version);
            var definitions = await LoadAsync(cancellationToken);

            // Si la versión cambió durante la lectura, no se publica: otra operación invalidó
            // la caché (por ejemplo, tras confirmar una escritura). Se devuelve lo leído, pero
            // la siguiente llamada volverá a cargar.
            if (Interlocked.Read(ref _version) == version)
            {
                _cache.Set(CacheKey, new CacheEntry(version, definitions), _ttl);
            }

            return ToDefinitions(definitions);
        }
        finally
        {
            _loadLock.Release();
        }
    }

    public void Invalidate()
    {
        Interlocked.Increment(ref _version);
        _cache.Remove(CacheKey);
    }

    private bool TryGetCached(out IReadOnlyDictionary<int, DefinitionSnapshot> definitions)
    {
        if (_cache.TryGetValue(CacheKey, out CacheEntry? entry)
            && entry is not null
            && entry.Version == Interlocked.Read(ref _version))
        {
            definitions = entry.Definitions;
            return true;
        }

        definitions = EmptySnapshot;
        return false;
    }

    private async Task<IReadOnlyDictionary<int, DefinitionSnapshot>> LoadAsync(CancellationToken cancellationToken)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.VacationDefinitions.AsNoTracking().ToListAsync(cancellationToken);
        var snapshot = new Dictionary<int, DefinitionSnapshot>(rows.Count);
        foreach (var row in rows)
        {
            snapshot[row.DefinitionId] = new DefinitionSnapshot(
                row.DefinitionId,
                row.Code,
                row.Name,
                row.VacationTypeCode,
                row.VacationTypeName,
                row.LastSyncAt);
        }

        return new ReadOnlyDictionary<int, DefinitionSnapshot>(snapshot);
    }

    private static IReadOnlyDictionary<int, VacationDefinition> ToDefinitions(
        IReadOnlyDictionary<int, DefinitionSnapshot> snapshot)
    {
        var result = new Dictionary<int, VacationDefinition>(snapshot.Count);
        foreach (var pair in snapshot)
        {
            var source = pair.Value;
            result[pair.Key] = new VacationDefinition
            {
                DefinitionId = source.DefinitionId,
                Code = source.Code,
                Name = source.Name,
                VacationTypeCode = source.VacationTypeCode,
                VacationTypeName = source.VacationTypeName,
                LastSyncAt = source.LastSyncAt,
            };
        }

        return result;
    }

    private static readonly IReadOnlyDictionary<int, DefinitionSnapshot> EmptySnapshot =
        new ReadOnlyDictionary<int, DefinitionSnapshot>(new Dictionary<int, DefinitionSnapshot>());

    private sealed record CacheEntry(long Version, IReadOnlyDictionary<int, DefinitionSnapshot> Definitions);

    private sealed record DefinitionSnapshot(
        int DefinitionId,
        string Code,
        string Name,
        string? VacationTypeCode,
        string? VacationTypeName,
        DateTime? LastSyncAt);
}
