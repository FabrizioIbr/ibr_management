using Ibr.Application.Auth;
using Ibr.Application.Maestros;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Portals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Ibr.Infrastructure.Maestros;

/// <summary>
/// Crea un DbContext por operación (fábrica): en Blazor Server el contexto Scoped vive todo el
/// circuito y dos esperas entrelazadas (cuadrícula + formulario + detalle) lo usaban a la vez.
/// </summary>
public sealed class MaestrosService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IServiceProvider services,
    IMemoryCache cache,
    IImpersonationWriteGuard? writeGuard = null) : IMaestrosService
{
    public IReadOnlyList<CatalogSchema> GetCatalogs()
    {
        using var db = dbContextFactory.CreateDbContext();
        return MaestrosCatalogRegistry.All.Select(catalog => catalog.GetSchema(db.Model)).ToList();
    }

    public CatalogSchema? FindCatalog(string slug)
    {
        using var db = dbContextFactory.CreateDbContext();
        return MaestrosCatalogRegistry.Find(slug)?.GetSchema(db.Model);
    }

    public async Task<IReadOnlyList<IDictionary<string, object?>>> GetRecordsAsync(string slug, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await Catalog(slug).GetRecordsAsync(new CatalogContext(db, services, cache), cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<LookupOption>>> GetLookupsAsync(string slug, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var catalog = Catalog(slug);
        var context = new CatalogContext(db, services, cache);
        var entityType = db.Model.FindEntityType(catalog.EntityType)!;
        var lookups = new Dictionary<string, IReadOnlyList<LookupOption>>();

        foreach (var field in catalog.GetSchema(db.Model).Fields.Where(field => field.ShowInForm))
        {
            var targetType = field.Kind switch
            {
                FieldKind.Lookup => entityType.FindProperty(field.Name)!.GetContainingForeignKeys().First().PrincipalEntityType.ClrType,
                FieldKind.MultiLookup => entityType.FindSkipNavigation(field.Name)!.TargetEntityType.ClrType,
                _ => null
            };

            if (targetType is not null && MaestrosCatalogRegistry.ForEntity(targetType) is { } target)
            {
                lookups[field.Name] = await target.GetOptionsAsync(context, cancellationToken);
            }
        }

        return lookups;
    }

    public async Task<SaveResult> SaveAsync(string slug, IDictionary<string, object?> values, CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var result = await Catalog(slug).SaveAsync(new CatalogContext(db, services, cache), values, cancellationToken);
        if (result.Succeeded) PortalCache.Invalidate();
        return result;
    }

    public async Task<SaveResult> DeleteAsync(string slug, object key, CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var result = await Catalog(slug).DeleteAsync(new CatalogContext(db, services, cache), key, cancellationToken);
        if (result.Succeeded) PortalCache.Invalidate();
        return result;
    }

    private static CatalogDefinition Catalog(string slug) =>
        MaestrosCatalogRegistry.Find(slug) ?? throw new KeyNotFoundException($"Catálogo '{slug}' no registrado.");
}
