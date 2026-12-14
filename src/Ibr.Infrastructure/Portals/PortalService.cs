using System.Diagnostics;
using Ibr.Application.Portals;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ibr.Infrastructure.Portals;

/// <summary>
/// Usa un DbContext propio por consulta: el layout lo llama en cada navegación mientras la página
/// usa el DbContext del circuito, y un DbContext no admite operaciones simultáneas.
/// </summary>
public sealed class PortalService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IMemoryCache cache,
    ILogger<PortalService>? logger = null) : IPortalService
{
    private readonly ILogger _log = logger ?? NullLogger<PortalService>.Instance;

    public long CacheVersion => PortalCache.Version;

    public async Task<IReadOnlyList<PortalDto>> GetPortalsAsync(int userId, CancellationToken cancellationToken = default)
    {
        // El menú se repite en cada navegación y casi nunca cambia: cinco minutos de caché evitan
        // cuatro consultas por navegación y, sobre todo, que un bloqueo del cron congele la UI.
        var cacheKey = PortalCache.UserKey(userId);
        var watch = Stopwatch.StartNew();
        if (cache.TryGetValue(cacheKey, out IReadOnlyList<PortalDto>? cached) && cached is not null)
        {
            _log.LogDebug("Portales usuario {UserId}: caché en {ElapsedMs} ms.", userId, watch.ElapsedMilliseconds);
            return cached;
        }

        var portals = await LoadAsync(userId, cancellationToken);
        Ibr.Infrastructure.Integrations.FunctionalCacheKeyRegistry.Track(cacheKey);
        cache.Set(cacheKey, portals, PortalCache.Duration);
        _log.LogInformation("Portales usuario {UserId}: carga sin caché en {ElapsedMs} ms.", userId, watch.ElapsedMilliseconds);
        return portals;
    }

    /// <summary>Invalida el menú cacheado de un usuario (p. ej. después de un warm-up).</summary>
    public void InvalidateCache(int userId) => cache.Remove(PortalCache.UserKey(userId));

    private async Task<IReadOnlyList<PortalDto>> LoadAsync(int userId, CancellationToken cancellationToken)
    {
        var total = Stopwatch.StartNew();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var contextMs = total.ElapsedMilliseconds;

        // Abrir la conexión aparte: así el cold start (pool vacío/TLS/login) no se confunde con
        // el comando, que es lo único que registra el log de EF.
        var openWatch = Stopwatch.StartNew();
        await db.Database.OpenConnectionAsync(cancellationToken);
        var openMs = openWatch.ElapsedMilliseconds;

        // Todas las lecturas son de solo lectura: no hace falta que EF siga los cambios.
        var rolesWatch = Stopwatch.StartNew();
        var roleIds = await db.AppUsers
            .AsNoTracking()
            .Where(user => user.UserId == userId && user.IsActive == true)
            .SelectMany(user => user.Roles.Select(role => role.RoleId))
            .ToListAsync(cancellationToken);
        var rolesMs = rolesWatch.ElapsedMilliseconds;

        var grantsWatch = Stopwatch.StartNew();
        var grantedPortalIds = await db.Portals
            .AsNoTracking()
            .Where(portal => portal.Users.Any(user => user.UserId == userId))
            .Select(portal => portal.PortalId)
            .ToListAsync(cancellationToken);
        var grantsMs = grantsWatch.ElapsedMilliseconds;

        // Proyección mínima: el menú solo necesita identidad, presentación y ruta de cada sección.
        var queryWatch = Stopwatch.StartNew();
        var portals = await db.Portals
            .AsNoTracking()
            .Where(portal => portal.DeletedAt == null && portal.IsActive)
            .Select(portal => new
            {
                portal.PortalId,
                portal.Name,
                portal.Code,
                portal.Description,
                portal.ColorHex,
                portal.Icon,
                portal.Status,
                portal.RoleId,
                Sections = portal.Sections
                    .Where(section => section.IsActive)
                    .OrderBy(section => section.DisplayOrder).ThenBy(section => section.Title)
                    .Select(section => new { section.SectionId, section.Title, section.Description, section.Icon, section.Route, section.SectionGroup, section.Status })
                    .ToList()
            })
            .OrderBy(portal => portal.Name)
            .ToListAsync(cancellationToken);
        var queryMs = queryWatch.ElapsedMilliseconds;

        var materializeWatch = Stopwatch.StartNew();
        var result = portals.Select(portal =>
        {
            // Un portal nunca es público por omisión: requiere asignación directa
            // en UserPortals o el rol configurado en Portals.RoleID.
            var restricted = true;
            var hasAccess = grantedPortalIds.Contains(portal.PortalId)
                || portal.RoleId is { } roleId && roleIds.Contains(roleId);

            return new PortalDto(
                portal.PortalId,
                portal.Name,
                portal.Code,
                portal.Description,
                portal.ColorHex,
                portal.Icon,
                PortalStatus.Label(portal.Status, PortalStatus.PortalOptions),
                PortalStatus.Is(portal.Status, PortalStatus.Available),
                restricted,
                hasAccess && userId > 0,
                portal.Sections.Select(section => new PortalSectionDto(
                    section.SectionId,
                    section.Title,
                    section.Description,
                    section.Icon,
                    section.Route,
                    string.IsNullOrWhiteSpace(section.SectionGroup) ? null : section.SectionGroup.Trim(),
                    PortalStatus.Is(section.Status, PortalStatus.SectionActive))).ToList());
        }).ToList();
        var materializeMs = materializeWatch.ElapsedMilliseconds;

        _log.LogInformation(
            "Portales usuario {UserId}: contexto {ContextMs} ms, conexión {OpenMs} ms, roles {RolesMs} ms, " +
            "permisos {GrantsMs} ms, consulta {QueryMs} ms, materialización {MaterializeMs} ms, total {TotalMs} ms.",
            userId, contextMs, openMs, rolesMs, grantsMs, queryMs, materializeMs, total.ElapsedMilliseconds);

        return result;
    }
}
