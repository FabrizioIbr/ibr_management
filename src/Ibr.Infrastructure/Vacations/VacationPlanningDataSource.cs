using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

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
    IVacationTeamService team,
    ILogger<VacationPlanningDataSource>? logger = null,
    IConfiguration? configuration = null,
    IExpiredDaysPolicyService? policyService = null) : IVacationPlanningDataSource
{
    private bool DiagnosticoMpav => configuration?.GetValue<bool>("DiagnosticoMpav") == true;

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
            policyService?.GetForMonth(YearMonth.Of(asOf)) ?? GlobalPolicy.ExpiredDaysPolicy);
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

    public async Task<RitmoInput?> GetRitmoInputAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        DateOnly asOf,
        int horizonMonths,
        RitmoPeriodInput? period = null,
        int? excludePlanId = null,
        CancellationToken cancellationToken = default)
    {
        var availability = await GetAvailabilityAsync(
            bossEmployeeId, employeeId, unrestricted, asOf, cancellationToken);
        if (availability is null) return null;

        var matrix = await team.GetMatrizAsync(bossEmployeeId, unrestricted, horizonMonths, cancellationToken);
        var row = matrix.Rows.FirstOrDefault(candidate => candidate.EmployeeId == employeeId);
        if (row is null) return null;

        var availableCents = AvailabilityCalculator.Calculate(availability).UsableCents;
        var usableNow = availableCents;
        if (DiagnosticoMpav)
        {
            logger?.LogInformation("[DIAG-MPAV] RitmoInput empleado={EmployeeId} asOf={AsOf} usable={Usable}", employeeId, asOf, PlanningCents.ToDays(usableNow));
        }

        await using var snapshotDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var snapshot = await VacationRitmoSnapshotLoader.LoadAsync(
            snapshotDb, row, asOf, excludePlanId, ResolveControlStart(configuration), cancellationToken);
        var maxGoce = row.LimitExpiration ?? row.NextExpiration ?? asOf.AddMonths(12);

        if (period is not null)
        {
            maxGoce = period.Limit;
            usableNow = period.EsTrunco
                ? PlanningCents.FromDays(Math.Max(0m, row.DiasTruncas > 0m ? row.DiasTruncas : period.Saldo))
                : Math.Min(availableCents, PlanningCents.FromDays(Math.Max(0m, period.Saldo)));
        }

        return new RitmoInput(
            asOf,
            maxGoce,
            snapshot.SBrutoCents,
            usableNow,
            snapshot.Existentes,
            "operativo",
            GlobalPolicy.SeparacionMinimaDias,
            GlobalPolicy.MaxDiasEleccion);
    }
    private static DateOnly ResolveControlStart(IConfiguration? configuration)
    {
        var raw = configuration?["PlanificacionControl:FechaInicioControlPlanificacion"];
        return DateOnly.TryParse(raw, out var value)
            ? value
            : PlanificacionControlOptions.DefaultStart;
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
