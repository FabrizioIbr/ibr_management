using Ibr.Application.Vacations.Fractionation;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Lectura de atribuciones persistidas. No escribe ni infiere: el motor decide cómo aplicar una
/// atribución a una solicitud, planificación o compra vigente.
/// </summary>
public sealed class VacationFractionationAttributionReader(
    IDbContextFactory<IbrDbContext> dbContextFactory)
{
    public async Task<IReadOnlyList<VacationFractionationPersistedAttribution>> GetForEmployeesAsync(
        IReadOnlyCollection<int> employeeIds,
        CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return [];

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.VacationFractionationAttributions
            .AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId))
            .ToListAsync(cancellationToken);
        return rows.Select(Map).ToList();
    }

    public async Task<IReadOnlyList<VacationFractionationPersistedAttribution>> GetForPeriodAsync(
        int employeeId,
        string vinculoLaboralId,
        string earningPeriodId,
        CancellationToken cancellationToken = default)
    {
        var vinculo = vinculoLaboralId.Trim();
        var earning = earningPeriodId.Trim();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.VacationFractionationAttributions
            .AsNoTracking()
            .Where(row => row.EmployeeId == employeeId
                          && row.VinculoLaboralId == vinculo
                          && row.EarningPeriodId == earning)
            .ToListAsync(cancellationToken);
        return rows.Select(Map).ToList();
    }

    internal static VacationFractionationPersistedAttribution Map(
        Ibr.Domain.Entities.VacationFractionationAttributionRecord row) =>
        new(
            row.AttributionId,
            row.EmployeeId,
            row.VinculoLaboralId,
            row.EarningPeriodId,
            row.OriginType,
            row.OriginId,
            VacationFractionationPersistenceMap.BlockFromDb(row.Block),
            row.Days,
            VacationFractionationPersistenceMap.AttributionFromDb(row.Attribution),
            row.EvidenceJson,
            row.CreatedByEmployeeId,
            row.CreatedByEmail,
            row.ModifiedAt,
            row.ModifiedByEmployeeId,
            row.ModifiedByEmail);
}
