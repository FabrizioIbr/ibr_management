using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations.Alerts;

/// <summary>
/// Calcula la necesidad del informe inicial (día 15) directamente desde el Ledger V2 vigente.
/// No lee snapshots operativos de Indicadores V1 ni exige un ciclo oficial V2.
/// <para>
/// Reglas:
/// - Los tramos <c>Legales</c> con vencimiento dentro de 3 meses son <b>críticos</b>; entre 3 y 6
///   meses son <b>altos</b>. Lo que vence más adelante no entra al informe.
/// - Los tramos <c>Legales_Vencidas</c> y los acumulados por convenio son obligaciones
///   <b>protegidas</b>: se incluyen como regularización/acumulado aunque su fecha ya haya pasado.
/// - Las truncas no son necesidad de planificación y se excluyen.
/// - La cobertura se reparte contra los tramos con FIFO y respetando el vencimiento. Un plan o
///   solicitud posterior al vencimiento no cubre ese tramo (salvo los tramos protegidos).
/// - Los planes eliminados, cancelados/espejo y duplicados no aportan cobertura. Una solicitud
///   válida de Buk registra cobertura aunque todavía no esté aprobada; la aprobación se informa
///   por separado.
/// </para>
/// </summary>
public static class VacationAlertRiskCalculator
{
    private static readonly string[] ClosedStatuses = ["rejected", "cancelled", "canceled"];

    public static VacationAlertEmployeeRisk Calculate(
        int employeeId,
        IReadOnlyList<VacationLedgerFinal> ledger,
        IReadOnlyList<VacationPlan> plans,
        IReadOnlyList<VacationRequest> requests,
        DateOnly asOf,
        ExpiredDaysPolicy policy,
        bool ledgerBloqueado,
        PlanningCoverageResult? planningCoverage = null)
    {
        var politica = policy == ExpiredDaysPolicy.Carry ? "Carry" : "Freeze";
        if (ledgerBloqueado) return VacationAlertEmployeeRisk.Bloqueado(politica);

        var slices = BuildRiskSlices(ledger, asOf);
        var periods = slices
            .Select(slice => new VacationAlertRiskPeriod(
                slice.Slice.Period ?? string.Empty,
                slice.Slice.BagType ?? string.Empty,
                slice.Slice.Expiration,
                slice.Slice.Days,
                slice.Clasificacion,
                slice.Slice.LedgerId,
                slice.Slice.EmploymentLinkId,
                slice.Slice.EarningPeriodId))
            .OrderBy(period => VacationAlertRiskClass.Rank(period.Clasificacion))
            .ThenBy(period => period.VenceEl ?? DateOnly.MaxValue)
            .ThenBy(period => period.Periodo, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var total = slices.Sum(slice => slice.Slice.Days);
        if (total <= 0m)
        {
            return new VacationAlertEmployeeRisk(
                0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, "normal", politica, [], false);
        }

        var riesgo = slices.Select(slice => slice.Slice).ToList();
        decimal planificado;
        decimal registrado;
        decimal aprobado;
        decimal coberturaUnica;
        if (planningCoverage is not null)
        {
            // El informe usa exactamente los planes/solicitudes reconocidos por Planificación.
            // Esto conserva cobertura de una solicitud formalmente vinculada aunque su fecha
            // haya pasado y siga pendiente en Buk.
            var conciliated = planningCoverage.CoverageItems
                .Where(item => item.Kind == PlanningCoverageKind.Conciliated)
                .ToList();
            planificado = Math.Min(total, planningCoverage.CoverageItems
                .Where(item => item.PlanId is not null)
                .Sum(item => item.Days));
            registrado = Math.Min(total, conciliated.Sum(item => item.Days));
            aprobado = Math.Min(total, conciliated
                .Where(item => string.Equals(item.RequestStatus, "approved", StringComparison.OrdinalIgnoreCase))
                .Sum(item => item.Days));
            coberturaUnica = Math.Min(total, planningCoverage.TotalPlanningCoverageDays);
        }
        else
        {
            var planRanges = BuildPlanRanges(employeeId, plans, asOf);
            var requestRanges = BuildRequestRanges(employeeId, requests, asOf, approvedOnly: false);
            var approvedRanges = BuildRequestRanges(employeeId, requests, asOf, approvedOnly: true);
            planificado = Allocate(planRanges, riesgo);
            registrado = Allocate(requestRanges, riesgo);
            aprobado = Allocate(approvedRanges, riesgo);
            coberturaUnica = Allocate(MergeRanges(planRanges.Concat(requestRanges)), riesgo);
        }

        var vencidos = slices.Where(slice => slice.Clasificacion == VacationAlertRiskClass.Regularizacion).Sum(slice => slice.Slice.Days);
        var acumulados = slices.Where(slice => slice.Clasificacion == VacationAlertRiskClass.Acumulado).Sum(slice => slice.Slice.Days);
        var criticos = slices.Where(slice => slice.Clasificacion == VacationAlertRiskClass.Critico).Sum(slice => slice.Slice.Days);
        var altos = slices.Where(slice => slice.Clasificacion == VacationAlertRiskClass.Alto).Sum(slice => slice.Slice.Days);

        var clasificacion = vencidos > 0m
            ? VacationAlertRiskClass.Regularizacion
            : acumulados > 0m || criticos > 0m
                ? VacationAlertRiskClass.Critico
                : altos > 0m
                    ? VacationAlertRiskClass.Alto
                    : "normal";

        return new VacationAlertEmployeeRisk(
            total,
            vencidos,
            acumulados,
            criticos,
            altos,
            planificado,
            registrado,
            aprobado,
            coberturaUnica,
            Math.Max(0m, total - coberturaUnica),
            clasificacion,
            politica,
            periods,
            false);
    }

    private static List<RiskSlice> BuildRiskSlices(IReadOnlyList<VacationLedgerFinal> ledger, DateOnly asOf)
    {
        var slices = new List<RiskSlice>();
        var criticalLimit = asOf.AddMonths(3);
        var highLimit = asOf.AddMonths(6);
        // La regla de Planificación usa Legales_Vencidas como fuente de deuda vencida cuando
        // existe esa bolsa; solo cuando no existe toma ExpiredDays de la bolsa Legales.
        var hasVencidasBag = ledger.Any(row =>
            string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.OrdinalIgnoreCase));

        foreach (var row in ledger)
        {
            var pending = Math.Max(0m, row.PendingBalance);
            var truncas = Math.Clamp(row.TruncatedDays, 0m, pending);
            var operational = pending - truncas;
            var accumulated = Math.Max(0m, row.AccumulatedDays);
            if (operational <= 0m && accumulated <= 0m) continue;

            var expiration = row.MaxUseDate ?? VacationLedgerDates.DefaultMaxUseDate(row);

            if (string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.OrdinalIgnoreCase))
            {
                // La parte rescatada por convenio es acumulada protegida; el resto es la deuda
                // vencida (regularización). Ambos son obligaciones y no se ocultan.
                Add(slices, row, accumulated, expiration, VacationAlertRiskClass.Acumulado, alwaysRisk: true);
                Add(slices, row, Math.Max(0m, operational - accumulated), expiration, VacationAlertRiskClass.Regularizacion, alwaysRisk: true);
                continue;
            }

            if (string.Equals(row.BagType, VacationLedgerCategory.LegalesAcumuladas, StringComparison.OrdinalIgnoreCase))
            {
                Add(slices, row, Math.Max(operational, accumulated), expiration, VacationAlertRiskClass.Acumulado, alwaysRisk: true);
                continue;
            }

            if (!string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase))
                continue;

            var expiredLegal = hasVencidasBag ? 0m : Math.Max(0m, row.ExpiredDays - accumulated);
            var currentLegal = Math.Max(0m, operational - accumulated - expiredLegal);
            Add(slices, row, accumulated, expiration, VacationAlertRiskClass.Acumulado, alwaysRisk: true);
            Add(slices, row, expiredLegal, expiration, VacationAlertRiskClass.Regularizacion, alwaysRisk: true);
            if (currentLegal <= 0m) continue;

            if (expiration is null)
            {
                // Sin vencimiento no es crítico ni alto: queda como saldo disponible.
                continue;
            }

            if (expiration < asOf)
            {
                // Vencido: se informa como regularización. La política efectiva se muestra en el
                // detalle para que el aprobador sepa si aún es regularizable (Carry) o congelado.
                Add(slices, row, currentLegal, expiration, VacationAlertRiskClass.Regularizacion, alwaysRisk: true);
            }
            else if (expiration <= criticalLimit)
            {
                Add(slices, row, currentLegal, expiration, VacationAlertRiskClass.Critico, alwaysRisk: false);
            }
            else if (expiration <= highLimit)
            {
                Add(slices, row, currentLegal, expiration, VacationAlertRiskClass.Alto, alwaysRisk: false);
            }
        }

        return slices;
    }

    private static void Add(
        List<RiskSlice> slices,
        VacationLedgerFinal row,
        decimal days,
        DateOnly? expiration,
        string clasificacion,
        bool alwaysRisk)
    {
        if (days <= 0m) return;
        slices.Add(new RiskSlice(
            new FifoSlice(
                days,
                expiration,
                AlwaysRisk: alwaysRisk,
                IgnoreExpirationCutoff: alwaysRisk,
                Period: row.Period,
                BagType: row.BagType,
                LedgerId: row.Id,
                EmploymentLinkId: row.VinculoLaboralId,
                EarningPeriodId: row.EarningPeriodId,
                IsProtectedAccumulation: clasificacion == VacationAlertRiskClass.Acumulado),
            clasificacion));
    }

    private static IReadOnlyList<(DateOnly Start, DateOnly End)> BuildPlanRanges(
        int employeeId,
        IReadOnlyList<VacationPlan> plans,
        DateOnly asOf) =>
        plans
            .Where(plan => plan.EmployeeId == employeeId)
            .Where(plan => plan.DeletedAt is null)
            .Where(plan => plan.FechaFinPropuesta >= asOf)
            .Where(plan => !string.Equals(VacationPlanOrigin.Resolve(plan), VacationPlanOrigin.BukEspejo, StringComparison.OrdinalIgnoreCase))
            .Where(plan => !IsClosed(plan.Estado))
            .GroupBy(plan => (plan.FechaInicioPropuesta, plan.FechaFinPropuesta))
            .Select(group => group
                .OrderByDescending(plan => string.Equals(plan.Estado, VacationPlanStatus.Confirmado, StringComparison.OrdinalIgnoreCase))
                .ThenBy(plan => plan.Id)
                .First())
            .Select(plan => (Start: plan.FechaInicioPropuesta < asOf ? asOf : plan.FechaInicioPropuesta, End: plan.FechaFinPropuesta))
            .ToList();

    private static IReadOnlyList<(DateOnly Start, DateOnly End)> BuildRequestRanges(
        int employeeId,
        IReadOnlyList<VacationRequest> requests,
        DateOnly asOf,
        bool approvedOnly) =>
        requests
            .Where(request => request.EmployeeId == employeeId)
            .Where(request => request.VacationId > 0)
            .Where(request => request.RequiereAuditoria != true)
            .Where(request => request.EndDate >= asOf)
            .Where(request => !IsClosed(request.Status))
            .Where(request => !string.Equals(request.EstadoMapeo, VacationRequestMapeoEstado.Corte, StringComparison.OrdinalIgnoreCase)
                              && !string.Equals(request.EstadoMapeo, VacationRequestMapeoEstado.MapeadaTemp, StringComparison.OrdinalIgnoreCase))
            .Where(request => !approvedOnly || IsApproved(request.Status))
            .GroupBy(request => (request.StartDate, request.EndDate))
            .Select(group => group
                .OrderByDescending(request => IsApproved(request.Status))
                .ThenBy(request => request.VacationId)
                .First())
            .Select(request => (Start: request.StartDate < asOf ? asOf : request.StartDate, End: request.EndDate))
            .ToList();

    /// <summary>
    /// Reparte los rangos de cobertura contra los tramos de riesgo con el mismo FIFO del motor.
    /// El pool solo contiene riesgo, así que <c>Total</c> es exactamente la porción cubierta.
    /// </summary>
    private static decimal Allocate(
        IReadOnlyList<(DateOnly Start, DateOnly End)> ranges,
        IReadOnlyList<FifoSlice> riskSlices)
    {
        if (ranges.Count == 0 || riskSlices.Count == 0) return 0m;

        var pool = FifoPool.Create(riskSlices);
        decimal covered = 0m;
        foreach (var (start, end) in ranges.OrderBy(range => range.Start).ThenBy(range => range.End))
        {
            if (end < start) continue;
            covered += pool.Allocate(start, end).Total;
        }

        return covered;
    }

    private static IReadOnlyList<(DateOnly Start, DateOnly End)> MergeRanges(
        IEnumerable<(DateOnly Start, DateOnly End)> ranges)
    {
        var ordered = ranges
            .Where(range => range.End >= range.Start)
            .OrderBy(range => range.Start)
            .ThenBy(range => range.End)
            .ToList();
        if (ordered.Count == 0) return [];

        var merged = new List<(DateOnly Start, DateOnly End)>();
        var current = ordered[0];
        foreach (var range in ordered.Skip(1))
        {
            if (range.Start <= current.End.AddDays(1))
            {
                current = (current.Start, range.End > current.End ? range.End : current.End);
            }
            else
            {
                merged.Add(current);
                current = range;
            }
        }

        merged.Add(current);
        return merged;
    }

    private static bool IsClosed(string? status) =>
        ClosedStatuses.Contains((status ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase);

    private static bool IsApproved(string? status) =>
        string.Equals((status ?? string.Empty).Trim(), "approved", StringComparison.OrdinalIgnoreCase);

    private sealed record RiskSlice(FifoSlice Slice, string Clasificacion);
}
