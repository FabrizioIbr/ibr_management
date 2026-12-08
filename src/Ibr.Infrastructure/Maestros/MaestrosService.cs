using System.Globalization;
using Ibr.Application.Auth;
using Ibr.Application.Maestros;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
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
    IImpersonationWriteGuard? writeGuard = null,
    TimeProvider? clock = null) : IMaestrosService
{
    public IReadOnlyList<CatalogSchema> GetCatalogs()
    {
        using var db = dbContextFactory.CreateDbContext();
        return MaestrosCatalogRegistry.All
            .Select(catalog => WithPolicyStatusField(catalog.GetSchema(db.Model)))
            .ToList();
    }

    public CatalogSchema? FindCatalog(string slug)
    {
        using var db = dbContextFactory.CreateDbContext();
        var schema = MaestrosCatalogRegistry.Find(slug)?.GetSchema(db.Model);
        return schema is null ? null : WithPolicyStatusField(schema);
    }

    public async Task<IReadOnlyList<IDictionary<string, object?>>> GetRecordsAsync(string slug, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var records = await Catalog(slug).GetRecordsAsync(new CatalogContext(db, services, cache), cancellationToken);
        return slug == "empleados"
            ? await AddPolicyStatusAsync(db, records, cancellationToken)
            : records;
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
        var catalog = Catalog(slug);
        // Los catálogos de Buk son de solo lectura salvo campos internos explícitamente habilitados
        // (ej. el jefe interno BossIdMap de Empleados, que Buk nunca escribe).
        if (catalog.SyncedFromBuk && (catalog.AdminEditableFields is null || catalog.AdminEditableFields.Count == 0))
        {
            return SaveResult.Fail("La información proviene de Buk y se actualiza por sincronización. No se edita manualmente desde Gestión Maestros.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (slug == "empleados" && await ValidateEmployeeBossMapAsync(db, values, cancellationToken) is { } error)
        {
            return SaveResult.Fail(error);
        }

        var result = await catalog.SaveAsync(new CatalogContext(db, services, cache), values, cancellationToken);
        if (result.Succeeded) PortalCache.Invalidate();
        return result;
    }

    public async Task<SaveResult> DeleteAsync(string slug, object key, CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        var catalog = Catalog(slug);
        if (catalog.SyncedFromBuk)
        {
            return SaveResult.Fail("La información proviene de Buk y se actualiza por sincronización. No se elimina manualmente desde Gestión Maestros.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var result = await catalog.DeleteAsync(new CatalogContext(db, services, cache), key, cancellationToken);
        if (result.Succeeded) PortalCache.Invalidate();
        return result;
    }

    private static CatalogDefinition Catalog(string slug) =>
        MaestrosCatalogRegistry.Find(slug) ?? throw new KeyNotFoundException($"Catálogo '{slug}' no registrado.");

    /// <summary>
    /// Un jefe interno no puede cerrar un ciclo (incluido apuntarse a sí mismo). Se recorre la
    /// cadena con la misma regla que usa la jerarquía: <c>BossIdMap ?? BossId</c>.
    /// </summary>
    private static async Task<string?> ValidateEmployeeBossMapAsync(
        IbrDbContext db,
        IDictionary<string, object?> values,
        CancellationToken cancellationToken)
    {
        if (!TryReadInt(values, "EmployeeId", out var employeeId)) return null;
        if (!TryReadInt(values, "BossIdMap", out var proposedBoss)) return null;
        if (proposedBoss == employeeId) return "El jefe interno no puede ser el propio empleado.";

        var visited = new HashSet<int>();
        var current = proposedBoss;
        while (current is { } currentId && visited.Add(currentId))
        {
            if (currentId == employeeId) return "El jefe interno generaría un ciclo en la jerarquía.";

            var row = await db.Employees
                .AsNoTracking()
                .Where(employee => employee.EmployeeId == currentId)
                .Select(employee => new { employee.BossId, employee.BossIdMap })
                .FirstOrDefaultAsync(cancellationToken);

            if (row is null) return null;
            current = row.BossIdMap ?? row.BossId;
        }

        return null;
    }

    private const string PolicyStatusField = "PoliticaVacacionalEstado";

    /// <summary>
    /// Campo virtual de solo lectura para distinguir en Maestros una política confirmada de un
    /// valor heredado, pendiente, ambiguo o desconocido. No se persiste ni se edita.
    /// </summary>
    private static CatalogSchema WithPolicyStatusField(CatalogSchema schema)
    {
        if (schema.Slug != "empleados"
            || schema.Fields.Any(field => field.Name == PolicyStatusField))
        {
            return schema;
        }

        var field = new FieldSchema(
            PolicyStatusField,
            "Política vacacional",
            FieldKind.Text,
            typeof(string),
            ShowInGrid: true,
            ShowInForm: false,
            Section: "Datos contractuales");

        return schema with { Fields = [.. schema.Fields, field] };
    }

    private async Task<IReadOnlyList<IDictionary<string, object?>>> AddPolicyStatusAsync(
        IbrDbContext db,
        IReadOnlyList<IDictionary<string, object?>> records,
        CancellationToken cancellationToken)
    {
        if (records.Count == 0) return records;

        var ids = records
            .Select(record => record.TryGetValue("EmployeeId", out var raw) && raw is not null
                ? Convert.ToInt32(raw, CultureInfo.InvariantCulture)
                : 0)
            .Where(id => id > 0)
            .Distinct()
            .ToArray();
        if (ids.Length == 0) return records;

        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.EmployeeId))
            .Select(employee => new { employee.EmployeeId, employee.HireDate, employee.DiasVacacionesAnuales })
            .ToListAsync(cancellationToken);
        var evidence = await db.PeriodosApiBuk
            .AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId))
            .ToListAsync(cancellationToken);
        var definitions = await db.VacationDefinitions
            .AsNoTracking()
            .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);
        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => ids.Contains(period.EmployeeId))
            .ToListAsync(cancellationToken);

        var evidenceByEmployee = evidence.ToLookup(row => row.EmployeeId);
        var periodsByEmployee = employeePeriods.ToLookup(period => period.EmployeeId);
        var statuses = new Dictionary<int, string>(employees.Count);
        var today = (clock ?? TimeProvider.System).PeruToday();
        foreach (var employee in employees)
        {
            DateOnly? vinculoStart = VacationPeriodResolver.ResolveAnchor(
                employee.HireDate, periodsByEmployee[employee.EmployeeId]);
            var resolution = VacationPolicyResolver.ResolveCurrent(
                evidenceByEmployee[employee.EmployeeId],
                definitions,
                today,
                vinculoStart,
                employee.DiasVacacionesAnuales);
            statuses[employee.EmployeeId] = PolicyStatusText(resolution);
        }

        foreach (var record in records)
        {
            if (record.TryGetValue("EmployeeId", out var raw) && raw is not null
                && statuses.TryGetValue(Convert.ToInt32(raw, CultureInfo.InvariantCulture), out var status))
            {
                record[PolicyStatusField] = status;
            }
        }

        return records;
    }

    private static string PolicyStatusText(VacationPolicyResolution resolution) => resolution.Status switch
    {
        VacationPolicyStatus.Confirmed =>
            $"Confirmada · {resolution.Name ?? resolution.Code ?? $"Def-{resolution.DefinitionId}"} · {resolution.NominalAnnualDays:0.##} días",
        VacationPolicyStatus.PendingReview =>
            $"Pendiente de validación · {resolution.Name ?? resolution.Code ?? $"Def-{resolution.DefinitionId}"}",
        VacationPolicyStatus.Ambiguous => "Ambígua · revisar definiciones",
        VacationPolicyStatus.Unknown => "Desconocida · requiere revisión",
        VacationPolicyStatus.Unverified when resolution.InheritedAnnualDays is { } inherited =>
            $"Heredada sin verificar · {inherited:0.##} días",
        VacationPolicyStatus.Unverified => "Sin evidencia de política",
        VacationPolicyStatus.NotAnnual => "Sin política anual ordinaria",
        VacationPolicyStatus.Administrative => "Bolsa administrativa independiente",
        _ => resolution.Status.ToString()
    };

    private static bool TryReadInt(IDictionary<string, object?> values, string key, out int? result)
    {
        result = null;
        if (!values.TryGetValue(key, out var raw) || raw is null) return false;
        if (raw is string text && string.IsNullOrWhiteSpace(text)) return false;
        result = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
        return true;
    }
}
