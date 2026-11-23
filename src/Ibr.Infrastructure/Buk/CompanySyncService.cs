using Ibr.Application.Buk;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Buk;

/// <summary>
/// Upsert de la tabla local <c>Companies</c> a partir de <c>GET /companies</c> de Buk.
/// No borra registros locales: solo inserta o actualiza por el ID de Buk (que es la PK).
/// </summary>
internal sealed class CompanySyncService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IBukApiClient bukApiClient,
    ILogger<CompanySyncService> logger,
    TimeProvider clock) : ICompanySyncService
{
    public async Task<CompanySyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default)
    {
        var companies = await bukApiClient.GetCompaniesAsync(connectionId, cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        // Marca de auditoría en UTC, no la hora del servidor.
        var now = clock.UtcStamp();
        var ids = companies.Select(company => company.Id).ToArray();
        var existing = await db.Companies
            .Where(company => ids.Contains(company.CompanyId))
            .ToDictionaryAsync(company => company.CompanyId, cancellationToken);

        var inserted = 0;
        var updated = 0;
        var unchanged = 0;

        foreach (var source in companies)
        {
            if (!existing.TryGetValue(source.Id, out var company))
            {
                company = new Company { CompanyId = source.Id, CreatedAt = now };
                db.Companies.Add(company);
                inserted++;
            }
            else
            {
                var before = $"{company.Name}|{company.Ruc}|{company.IsActive}";
                ApplyCompanyFields(company, source);
                if ($"{company.Name}|{company.Ruc}|{company.IsActive}" != before) updated++;
                else unchanged++;
                company.UpdatedAt = now;
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Sincronización de empresas completada. Leídas: {Fetched}, nuevas: {Inserted}, actualizadas: {Updated}, sin cambios: {Unchanged}.",
            companies.Count, inserted, updated, unchanged);
        return new CompanySyncResult(companies.Count, inserted, updated, unchanged);
    }

    private static void ApplyCompanyFields(Company company, BukCompany source)
    {
        company.Name = Truncate(source.Name, 200) ?? $"Empresa {source.Id}";
        company.Ruc = Truncate(source.Ruc, 20);
        company.IsActive = source.Status is null || !string.Equals(source.Status, "inactive", StringComparison.OrdinalIgnoreCase);
    }

    private static string? Truncate(string? value, int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length <= maxLength ? text : text[..maxLength];
    }
}
