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
    decimal AccumulatedDays,
    decimal ReservedDays = 0m);

/// <summary>
/// Adaptador C4 -> motor MPAV. No calcula reglas: solo clasifica los saldos reales
/// por bolsa y arma la proyección mensual que ya existe en la matriz.
/// </summary>
public sealed class VacationPlanningDataSource(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationTeamService team,
    ILogger<VacationPlanningDataSource>? logger = null,
    IConfiguration? configuration = null,
    IExpiredDaysPolicyService? policyService = null,
    IPlanningLedgerReader? planningLedgerReader = null) : IVacationPlanningDataSource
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
        => await GetAvailabilityCoreAsync(
            bossEmployeeId, employeeId, unrestricted, asOf, includeReservations: true, cancellationToken);

    private async Task<AvailabilityBucketsInput?> GetAvailabilityCoreAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        DateOnly asOf,
        bool includeReservations,
        CancellationToken cancellationToken)
    {
        if (!await IsInScopeAsync(bossEmployeeId, employeeId, unrestricted, cancellationToken))
        {
            return null;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var snapshot = await (planningLedgerReader ?? new OfficialV2PlanningLedgerReader(TimeProvider.System))
            .LoadAsync(db, [employeeId], asOf, cancellationToken);

        if (snapshot.BlockedEmployees.Contains(employeeId))
        {
            return null;
        }

        var employee = await db.Employees.AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == employeeId, cancellationToken);
        var periods = await db.EmployeePeriods.AsNoTracking()
            .Where(period => period.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);

        IReadOnlyList<VacationLaborLink> links;
        try
        {
            links = employee is null ? [] : VacationLaborLinkResolver.Resolve(employee, periods);
        }
        catch
        {
            links = [];
        }

        var employeeRows = snapshot.Rows
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .ToList();

        // Con reingresos se planifica solo con el vínculo vigente: los derechos de contrataciones
        // anteriores no se consumen ni se mezclan por coincidir la etiqueta anual.
        if (links.Count > 1)
        {
            var currentVinculo = VacationLaborLinkResolver.Current(links)?.VinculoLaboralId;
            employeeRows = employeeRows
                .Where(row => SameText(row.VinculoLaboralId, currentVinculo))
                .ToList();
        }

        var ledgerRows = employeeRows
            .Select(row => new LedgerBalanceRow(
                row.BagType,
                row.PendingBalance,
                row.TruncatedDays,
                row.AccumulatedDays,
                includeReservations ? row.ReservasAprobadas : 0m))
            .ToList();

        if (ledgerRows.Count == 0)
        {
            return null;
        }

        var buckets = Classify(
            ledgerRows,
            policyService?.GetForMonth(YearMonth.Of(asOf)) ?? GlobalPolicy.ExpiredDaysPolicy);

        var suspense = snapshot.SuspenseByEmployee.GetValueOrDefault(employeeId);
        buckets = ApplyOpeningAdjustments(buckets, snapshot.Rows, suspense);

        // Las reservas que no pudieron imputarse a una fila C4 siguen siendo compromisos. Se
        // reutiliza el hold dinámico del ledger, sin inventar período/bolsa y sin restar dos veces
        // las reservas que ya están en C4.ReservasAprobadas.
        if (includeReservations)
        {
            var currentVinculo = links.Count > 1
                ? VacationLaborLinkResolver.Current(links)?.VinculoLaboralId
                : null;
            var holdDays = snapshot.Holds
                .Where(hold => hold.EmployeeId == employeeId
                               && (currentVinculo is null
                                   || SameText(hold.VinculoLaboralId, currentVinculo)))
                .Sum(hold => hold.ReservasSinAsignar);
            if (holdDays > 0m)
                buckets = buckets with { HoldCents = PlanningCents.FromDays(holdDays) };
        }

        return buckets;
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
            .Sum(row => Math.Max(0m, row.PendingBalance - row.TruncatedDays - row.ReservedDays));
        var truncasCurrent = rows
            .Where(row => row.BagType == VacationLedgerCategory.Legales)
            .Sum(row => Math.Max(0m, Math.Min(row.PendingBalance, row.TruncatedDays)
                - Math.Max(0m, row.ReservedDays - Math.Max(0m, row.PendingBalance - row.TruncatedDays))));
        var acumuladasCurrent = rows
            .Where(row => row.BagType == VacationLedgerCategory.Legales)
            .Sum(row => Math.Max(0m, row.AccumulatedDays));
        var legalExpired = rows
            .Where(row => row.BagType == VacationLedgerCategory.LegalesVencidas)
            .Sum(row => Math.Max(0m, row.PendingBalance - row.AccumulatedDays - row.ReservedDays));
        var acumuladasExpired = rows
            .Where(row => row.BagType == VacationLedgerCategory.LegalesVencidas)
            .Sum(row => Math.Max(0m, row.AccumulatedDays
                - Math.Max(0m, row.ReservedDays - Math.Max(0m, row.PendingBalance - row.AccumulatedDays))))
            + rows
                .Where(row => row.BagType == VacationLedgerCategory.LegalesAcumuladas)
                .Sum(row => Math.Max(0m, row.PendingBalance - row.ReservedDays));

        return new AvailabilityBucketsInput(
            PlanningCents.FromDays(legalCurrent),
            PlanningCents.FromDays(truncasCurrent),
            PlanningCents.FromDays(acumuladasCurrent),
            PlanningCents.FromDays(legalExpired),
            PlanningCents.FromDays(acumuladasExpired),
            policy);
    }

    /// <summary>
    /// Ajusta la proyección Temp: los saldos negativos por período y el suspense del vínculo
    /// reducen el disponible sin inventar períodos ni modificar las filas reconstruidas.
    /// </summary>
    public static AvailabilityBucketsInput ApplyOpeningAdjustments(
        AvailabilityBucketsInput buckets,
        IReadOnlyList<VacationLedgerFinal> rows,
        decimal suspenseDays)
    {
        var negative = rows
            .Where(row => !string.IsNullOrEmpty(row.Period) && row.PendingBalance < 0m)
            .Sum(row => row.PendingBalance);
        var deficit = PlanningCents.FromDays(Math.Max(0m, -negative) + Math.Max(0m, suspenseDays));
        if (deficit <= 0) return buckets;

        var legal = buckets.LegalCurrentCents;
        var truncas = buckets.TruncasCurrentCents;
        var expired = buckets.LegalExpiredCents;

        var take = Math.Min(deficit, Math.Max(0, legal));
        legal -= take;
        deficit -= take;

        take = Math.Min(deficit, Math.Max(0, truncas));
        truncas -= take;
        deficit -= take;

        take = Math.Min(deficit, Math.Max(0, expired));
        expired -= take;

        return buckets with
        {
            LegalCurrentCents = legal,
            TruncasCurrentCents = truncas,
            LegalExpiredCents = expired,
        };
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
        // Las solicitudes aprobadas ya aparecen como bloques únicos en Existentes. No volver a
        // descontar sus reservas del saldo que alimenta el ritmo.
        var availability = await GetAvailabilityCoreAsync(
            bossEmployeeId, employeeId, unrestricted, asOf, includeReservations: false, cancellationToken);
        if (availability is null) return null;

        var matrix = await team.GetMatrizAsync(bossEmployeeId, unrestricted, horizonMonths, cancellationToken, targetEmployeeId: employeeId);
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
    private static bool SameText(string? left, string? right) =>
        string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.OrdinalIgnoreCase);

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
