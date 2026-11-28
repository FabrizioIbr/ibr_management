using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

public sealed record LedgerBalanceRow(
    string BagType,
    decimal PendingBalance,
    decimal TruncatedDays,
    decimal AccumulatedDays);

/// <summary>
/// Adaptador C4 -> motor MPAV. No calcula reglas: solo clasifica los saldos reales
/// por bolsa y arma la proyección mensual que ya existe en la matriz.
/// </summary>
public sealed class VacationPlanningDataSource(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationTeamService team) : IVacationPlanningDataSource
{
    private static readonly PlanningPolicy GlobalPolicy = new(
        Id: "mpav-global-carry",
        Scope: PolicyScope.Global,
        ScopeId: null,
        ValidFrom: new DateOnly(2020, 1, 1),
        ValidTo: null,
        ExpiredDaysPolicy: ExpiredDaysPolicy.Carry);

    public async Task<AvailabilityBucketsInput?> GetAvailabilityAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        DateOnly asOf,
        CancellationToken cancellationToken = default)
    {
        if (!await IsInScopeAsync(bossEmployeeId, employeeId, unrestricted, cancellationToken))
        {
            return null;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .Select(row => new
            {
                row.BagType,
                row.PendingBalance,
                row.TruncatedDays,
                row.AccumulatedDays
            })
            .ToListAsync(cancellationToken);

        if (rows.Count == 0)
        {
            return null;
        }

        return Classify(
            rows.Select(row => new LedgerBalanceRow(
                row.BagType,
                row.PendingBalance,
                row.TruncatedDays,
                row.AccumulatedDays)).ToList(),
            GlobalPolicy.ExpiredDaysPolicy);
    }

    /// <summary>
    /// Clasificación pura de filas C4. Se separa del EF para poder probarla sin BD.
    /// </summary>
    public static AvailabilityBucketsInput Classify(
        IReadOnlyList<LedgerBalanceRow> rows,
        ExpiredDaysPolicy policy)
    {
        var legalCurrent = rows
            .Where(row => row.BagType == VacationLedgerCategory.Legales)
            .Sum(row => Math.Max(0m, row.PendingBalance - row.TruncatedDays));
        var truncasCurrent = rows
            .Where(row => row.BagType == VacationLedgerCategory.Legales)
            .Sum(row => Math.Max(0m, Math.Min(row.PendingBalance, row.TruncatedDays)));
        var acumuladasCurrent = rows
            .Where(row => row.BagType == VacationLedgerCategory.Legales)
            .Sum(row => Math.Max(0m, row.AccumulatedDays));
        var legalExpired = rows
            .Where(row => row.BagType == VacationLedgerCategory.LegalesVencidas)
            .Sum(row => Math.Max(0m, row.PendingBalance - row.AccumulatedDays));
        var acumuladasExpired = rows
            .Where(row => row.BagType == VacationLedgerCategory.LegalesVencidas)
            .Sum(row => Math.Max(0m, row.AccumulatedDays))
            + rows
                .Where(row => row.BagType == VacationLedgerCategory.LegalesAcumuladas)
                .Sum(row => Math.Max(0m, row.PendingBalance));

        return new AvailabilityBucketsInput(
            PlanningCents.FromDays(legalCurrent),
            PlanningCents.FromDays(truncasCurrent),
            PlanningCents.FromDays(acumuladasCurrent),
            PlanningCents.FromDays(legalExpired),
            PlanningCents.FromDays(acumuladasExpired),
            policy);
    }

    public async Task<PostponementInput?> GetPostponementAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        DateOnly asOf,
        int horizonMonths,
        CancellationToken cancellationToken = default)
    {
        var availability = await GetAvailabilityAsync(
            bossEmployeeId, employeeId, unrestricted, asOf, cancellationToken);
        if (availability is null) return null;

        var matrix = await team.GetMatrizAsync(bossEmployeeId, unrestricted, cancellationToken);
        var row = matrix.Rows.FirstOrDefault(candidate => candidate.EmployeeId == employeeId);
        if (row is null) return null;

        var usableNow = AvailabilityCalculator.Calculate(availability).UsableCents;
        var riskNow = PlanningCents.FromDays(row.DiasEnRiesgo);
        var maxGoce = row.LimitExpiration ?? row.NextExpiration ?? asOf.AddMonths(12);
        var accrual = matrix.DevengoRows.FirstOrDefault(candidate => candidate.EmployeeId == employeeId);
        var monthCount = Math.Max(1, horizonMonths);
        var later = new List<PostponementMonthInput>();

        foreach (var (month, index) in matrix.Months
                     .Skip(1)
                     .Take(Math.Max(0, monthCount - 1))
                     .Select((month, index) => (month, index)))
        {
            var cell = accrual?.Months.FirstOrDefault(candidate =>
                candidate.Year == month.Year && candidate.Month == month.Month);
            var risk = row.MonthlyRisks.FirstOrDefault(candidate =>
                candidate.Year == month.Year && candidate.Month == month.Month);
            var usable = cell is null
                ? usableNow
                : PlanningCents.FromDays(Math.Max(0m,
                    cell.ProjectedBalance
                    + row.DiasPrioritarios
                    + row.DiasAcumulados
                    + row.DiasTruncas));

            later.Add(new PostponementMonthInput(
                index + 1,
                new DateOnly(month.Year, month.Month, 1),
                usable,
                PlanningCents.FromDays(risk?.RemainingDays ?? 0m)));
        }

        return new PostponementInput(
            usableNow,
            riskNow,
            asOf,
            maxGoce,
            GlobalPolicy.BloqueA * 100,
            GlobalPolicy.MaxConsecutivos,
            GlobalPolicy.SeparacionMinimaDias,
            GlobalPolicy.MargenBukDias,
            GlobalPolicy.MaxDiasEleccion,
            later);
    }

    private async Task<bool> IsInScopeAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        CancellationToken cancellationToken)
    {
        var balances = await team.GetBalancesAsync(bossEmployeeId, unrestricted, cancellationToken);
        return balances.Any(candidate => candidate.EmployeeId == employeeId);
    }
}
