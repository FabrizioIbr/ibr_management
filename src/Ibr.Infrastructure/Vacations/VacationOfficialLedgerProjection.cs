using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Mantiene <c>Vacaciones_LedgerFinal</c> como espejo de la proyección oficial V2 después de
/// publicar movimientos, cierres y ajustes de truncas. La fuente de lectura sigue siendo
/// <see cref="OfficialV2PlanningLedgerReader"/>.
/// </summary>
internal static class VacationOfficialLedgerProjection
{
    public static async Task SynchronizeAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        TimeProvider clock,
        CancellationToken cancellationToken = default)
    {
        await VacationSystemWriteGuard.Instance.EnsureCanWriteAsync(cancellationToken);
        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return;

        await VacationC4EvidenceIncorporation.EnsureAsync(
            db, ids, asOf, clock.UtcStamp(), cancellationToken, VacationSystemWriteGuard.Instance);

        var reader = new OfficialV2PlanningLedgerReader(clock);
        var snapshot = await reader.LoadAsync(db, ids, asOf, cancellationToken);
        var projected = snapshot.Rows
            .Where(row => ids.Contains(row.EmployeeId) && row.IsCurrent)
            .GroupBy(row => (row.EmployeeId, row.Period, row.BagType))
            .Select(group => group.First())
            .ToList();

        var conventionPeriods = (await db.VacationMovements
                .AsNoTracking()
                .Where(movement => ids.Contains(movement.EmployeeId)
                                   && movement.State == VacationMovementState.Vigente
                                   && movement.Type == VacationMovementType.Vencimiento
                                   && movement.ReferenceType == "Convenio")
                .GroupBy(movement => new { movement.EmployeeId, movement.Period })
                .Select(group => new { group.Key.EmployeeId, group.Key.Period, Days = group.Sum(item => item.Days) })
                .ToListAsync(cancellationToken))
            .Where(group => group.Days > 0.01m)
            .Select(group => (group.EmployeeId, group.Period))
            .ToHashSet();

        var current = await db.LedgerFinales
            .Where(row => ids.Contains(row.EmployeeId) && row.IsCurrent)
            .ToListAsync(cancellationToken);
        var currentByKey = current
            .GroupBy(row => (row.EmployeeId, row.Period, row.BagType))
            .ToDictionary(group => group.Key, group => group.First());

        var legalMaxUse = projected
            .Where(row => row.BagType == VacationLedgerCategory.Legales)
            .GroupBy(row => (row.EmployeeId, row.Period))
            .ToDictionary(group => group.Key, group => group.First().MaxUseDate);
        foreach (var legal in current.Where(row => row.BagType == VacationLedgerCategory.Legales))
        {
            legalMaxUse.TryAdd((legal.EmployeeId, legal.Period), legal.MaxUseDate);
        }

        foreach (var source in projected.Where(row => row.BagType == VacationLedgerCategory.LegalesVencidas))
        {
            if (!legalMaxUse.TryGetValue((source.EmployeeId, source.Period), out var baseDate))
                baseDate = source.MaxUseDate;

            source.MaxUseDate = conventionPeriods.Contains((source.EmployeeId, source.Period))
                ? baseDate?.AddYears(1)
                : baseDate;
        }
        var projectedKeys = projected
            .Select(row => (row.EmployeeId, row.Period, row.BagType))
            .ToHashSet();
        var now = clock.UtcStamp();

        foreach (var source in projected)
        {
            var key = (source.EmployeeId, source.Period, source.BagType);
            if (!currentByKey.TryGetValue(key, out var target))
            {
                target = new VacationLedgerFinal
                {
                    EmployeeId = source.EmployeeId,
                    Period = source.Period,
                    BagType = source.BagType,
                    IsCurrent = true,
                };
                db.LedgerFinales.Add(target);
                currentByKey[key] = target;
            }

            target.PeriodStartDate = source.PeriodStartDate;
            target.PeriodEndDate = source.PeriodEndDate;
            target.MaxUseDate = source.MaxUseDate;
            target.EarnedDays = source.EarnedDays;
            target.TakenDays = source.TakenDays;
            target.CompensatedDays = source.CompensatedDays;
            target.AdvancedDays = source.AdvancedDays;
            target.ExpiredDays = source.ExpiredDays;
            target.TruncatedDays = source.TruncatedDays;
            target.AccumulatedDays = source.AccumulatedDays;
            target.PendingBalance = source.PendingBalance;
            target.ReservasAprobadas = source.ReservasAprobadas;
            target.SuspenseDays = source.SuspenseDays;
            target.VinculoLaboralId ??= source.VinculoLaboralId;
            target.EarningPeriodId ??= source.EarningPeriodId;
            target.Confidence ??= source.Confidence;
            target.IsCurrent = true;
            target.CalculatedAt = now;
        }

        foreach (var row in current)
        {
            if (projectedKeys.Contains((row.EmployeeId, row.Period, row.BagType))) continue;
            row.IsCurrent = false;
            row.CalculatedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
