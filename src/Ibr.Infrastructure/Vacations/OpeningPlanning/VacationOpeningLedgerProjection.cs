using Ibr.Domain.Entities;

namespace Ibr.Infrastructure.Vacations;

public sealed record OpeningTempLedgerRow(
    int TempLedgerId,
    int EmployeeId,
    string Period,
    decimal Ganadas,
    decimal Tomadas,
    decimal Compensadas,
    decimal Truncas,
    decimal SaldoPendiente,
    decimal ReservasAprobadas,
    string Confianza,
    string LedgerType = VacationLedgerCategory.Legales,
    decimal Acumuladas = 0m);

/// <summary>
/// Proyección pura Temp -> forma <see cref="VacationLedgerFinal"/> que ya consumen
/// <c>VacationTeamService</c> y <c>VacationPlanningDataSource</c>. No escribe ni recalcula
/// derechos: solo deriva fechas de período desde el HireDate y clasifica la bolsa vencida.
/// </summary>
public static class VacationOpeningLedgerProjection
{
    public static IReadOnlyList<VacationLedgerFinal> Map(
        IReadOnlyList<OpeningTempLedgerRow> tempRows,
        IReadOnlyDictionary<int, DateOnly?> hireDates,
        IReadOnlyDictionary<int, decimal> suspenseByEmployee,
        DateOnly asOf)
    {
        var result = new List<VacationLedgerFinal>(tempRows.Count + suspenseByEmployee.Count);
        foreach (var row in tempRows)
        {
            var hireDate = hireDates.GetValueOrDefault(row.EmployeeId);
            var dates = DerivePeriodDates(row.Period, hireDate);
            var maxUseDate = dates?.End.AddYears(1);
            var expired = maxUseDate is { } maxUse && maxUse < asOf;
            var persistedType = row.LedgerType?.Trim() ?? string.Empty;
            var pending = row.SaldoPendiente - row.ReservasAprobadas;
            var bagType = persistedType switch
            {
                VacationLedgerCategory.LegalesVencidas => VacationLedgerCategory.LegalesVencidas,
                VacationLedgerCategory.LegalesAcumuladas => VacationLedgerCategory.LegalesVencidas,
                VacationLedgerCategory.Legales => expired
                    ? VacationLedgerCategory.LegalesVencidas
                    : VacationLedgerCategory.Legales,
                _ => expired ? VacationLedgerCategory.LegalesVencidas : VacationLedgerCategory.Legales,
            };
            var accumulated = bagType == VacationLedgerCategory.LegalesVencidas
                ? Math.Clamp(row.Acumuladas, 0m, Math.Max(0m, pending))
                : 0m;

            result.Add(new VacationLedgerFinal
            {
                Id = row.TempLedgerId,
                EmployeeId = row.EmployeeId,
                Period = row.Period,
                PeriodStartDate = dates?.Start,
                PeriodEndDate = dates?.End,
                MaxUseDate = maxUseDate,
                BagType = bagType,
                EarnedDays = row.Ganadas,
                TakenDays = row.Tomadas,
                CompensatedDays = row.Compensadas,
                AdvancedDays = 0m,
                ExpiredDays = 0m,
                TruncatedDays = row.Truncas,
                AccumulatedDays = accumulated,
                PendingBalance = pending,
                CalculatedAt = DateTime.UtcNow,
                IsCurrent = true,
            });
        }

        foreach (var (employeeId, suspense) in suspenseByEmployee)
        {
            if (suspense <= 0m) continue;
            result.Add(new VacationLedgerFinal
            {
                Id = -employeeId,
                EmployeeId = employeeId,
                Period = string.Empty,
                BagType = VacationLedgerCategory.Legales,
                PendingBalance = -suspense,
                CalculatedAt = DateTime.UtcNow,
                IsCurrent = true,
            });
        }

        return result;
    }

    public static (DateOnly Start, DateOnly End)? DerivePeriodDates(string? period, DateOnly? hireDate)
    {
        if (hireDate is not { } hire || string.IsNullOrWhiteSpace(period)) return null;
        if (period.Length < 4 || !int.TryParse(period[..4], out var startYear)) return null;

        var start = hire.AddYears(startYear - hire.Year);
        return (start, start.AddYears(1).AddDays(-1));
    }
}
