using Ibr.Application.Vacations.Planning;

namespace Ibr.Application.Vacations.Indicators;

/// <summary>
/// Embudo de planificación con dos dimensiones.
/// <para>
/// <b>Riesgo</b>: <c>Necesario</c> es la suma de días del FIFO que <b>tienen vencimiento</b> dentro
/// de la ventana de alerta del mes evaluado (puede incluir diciembre/enero en el reporte de
/// noviembre). Es un subconjunto del saldo total.
/// </para>
/// <para>
/// <b>Gestión general</b>: el <c>SaldoTotal</c> es la torta completa (riesgo + disponible) y los
/// totales (<c>*Total</c>) incluyen todos los días, tengan o no vencimiento. Los planes y las
/// solicitudes se imputan por día al mes calendario en que caen.
/// </para>
/// Las etapas no se descuentan entre sí: planificado, registrado y gozado son valores absolutos del
/// período, y el <c>Remanente</c> (riesgo sin plan) se reporta aparte.
/// </summary>
public static class IndicatorFunnelCalculator
{
    public static FunnelEntry Compute(FunnelInput input)
    {
        var reportStart = input.ReportMonth.FirstDay;
        var reportEnd = reportStart.AddMonths(1).AddDays(-1);
        var horizonEnd = reportStart.AddDays(Math.Max(1, input.HorizonDays));

        // ---- Saldo del período ----
        // Los tramos llegan con los días que quedaban al INICIO del mes (el servicio ya descontó el
        // consumo anterior). Es riesgo el saldo que vence dentro de la ventana de alerta; el resto
        // queda como disponible, aunque venza más adelante.
        var riskSlices = input.Slices
            .Where(slice => slice.AlwaysRisk
                            || (slice.Expiration is { } expiration
                                && expiration >= reportStart
                                && expiration <= horizonEnd))
            .ToList();

        // NECESARIO: saldo con vencimiento dentro de la ventana. Nunca el saldo total.
        var necesario = riskSlices.Sum(slice => slice.Days);

        // DISPONIBLE: todo el saldo que no es riesgo del período, incluidos los tramos que vencen
        // fuera de la ventana y los que no vencen nunca.
        var saldoTotal = input.Slices.Sum(slice => slice.Days);
        var disponible = Math.Max(0, saldoTotal - necesario);

        // ---- Gozado del período, dinámico hasta hoy y recortado al mes ----
        var executedRanges = input.Requests
            .Where(request => request.Status == "approved"
                              && request.Start <= input.Today
                              && request.End >= reportStart)
            .OrderBy(request => request.Start)
            .ThenBy(request => request.VacationId)
            .Select(request =>
            {
                var start = request.Start < reportStart ? reportStart : request.Start;
                var end = request.End < input.Today ? request.End : input.Today;
                if (end > reportEnd) end = reportEnd;
                return (Start: start, End: end);
            })
            .Where(range => range.End >= range.Start)
            .ToList();

        decimal ejecutadoRiesgo, ejecutadoTotal, cortado;
        if (input.Allocations is { Count: > 0 } allocations)
        {
            // Fuente única de verdad: las asignaciones reales del motor FIFO.
            (ejecutadoRiesgo, ejecutadoTotal) = ExecutedFromTrace(allocations, reportStart, reportEnd, input.Today, horizonEnd);
            cortado = 0;
        }
        else
        {
            // Compatibilidad con llamadas que aún no envían trazabilidad. El total se reparte
            // contra el saldo elegible para no contar días que en realidad consumieron truncos
            // o que exceden el saldo gestionable.
            var (risk, cut) = AllocateRisk(riskSlices, executedRanges);
            ejecutadoRiesgo = risk;
            ejecutadoTotal = AllocateRisk(input.Slices, executedRanges).Days;
            cortado = cut;
        }

        var ejecutadoNormal = Math.Max(0, ejecutadoTotal - ejecutadoRiesgo);

        // ---- Planificado y registrado: actividad imputada al mes calendario ----
        // Un plan/solicitud que cruza de mes se reparte por días: 28–30/11 a noviembre y
        // 01–04/12 a diciembre. Un plan que empieza y termina en otro mes no entra aquí.
        // La etapa «Planificado» es exclusivamente planificación LOCAL del aprobador. Los planes
        // espejo (BukEspejo) existen solo para conciliar la solicitud BUK y no deben inflar esta
        // etapa; su cobertura se reporta en «Registrado».
        var plans = input.Plans
            .Where(plan => !plan.IsMirror)
            .Where(plan => plan.End >= reportStart && plan.Start <= reportEnd)
            .OrderBy(plan => plan.Start)
            .ThenBy(plan => plan.PlanId)
            .ToList();

        var planRanges = plans
            .Select(plan => MonthRange(plan.Start, plan.End, reportStart, reportEnd))
            .ToList();

        // Confirmado en BUK: solo solicitudes aprobadas y conciliadas de forma exacta.
        // submitted/pre_approved no cuentan como confirmado ni reducen la necesidad.
        var exactRequests = input.Requests
            .Where(request => request.MatchedExact
                              && IsApproved(request.Status)
                              && request.End >= reportStart
                              && request.Start <= reportEnd)
            .OrderBy(request => request.Start)
            .ThenBy(request => request.VacationId)
            .ToList();

        var exactRanges = exactRequests
            .Select(request => MonthRange(request.Start, request.End, reportStart, reportEnd))
            .ToList();

        var orphanRequests = input.Requests
            .Where(request => !request.MatchedExact
                              && IsApproved(request.Status)
                              && request.End >= reportStart
                              && request.Start <= reportEnd)
            .ToList();

        var orphanRanges = orphanRequests
            .Select(request => MonthRange(request.Start, request.End, reportStart, reportEnd))
            .ToList();

        // Cobertura única: unión de plan local y solicitud BUK conciliada. Evita que el mismo día
        // cuente dos veces cuando la solicitud coincide con su plan.
        var coveredRanges = MergeRanges(planRanges.Concat(exactRanges));
        var (coberturaRiesgo, _) = AllocateRisk(riskSlices, coveredRanges, reportStart);

        // La misma solicitud/plan puede cubrir primero los días que vencen y luego el saldo normal.
        // El reparto FIFO contra el riesgo devuelve solo la porción de riesgo; el resto es normal.
        var (planificadoRiesgo, _) = AllocateRisk(riskSlices, planRanges, reportStart);

        var (registradoRiesgo, _) = AllocateRisk(riskSlices, exactRanges, reportStart);

        // Los totales se aplican contra el saldo elegible (sin truncos ni vencidos congelados).
        // Si una planificación/solicitud excede ese saldo, el exceso no se contabiliza.
        var planificadoTotal = AllocateRisk(input.Slices, planRanges).Days;
        // Una solicitud auto-conciliada tiene un plan exacto con sus mismas fechas: suma en
        // "Planificado" y en "Confirmado" a la vez, sin quedar como registrada sin plan.
        var registradoTotal = AllocateRisk(input.Slices, exactRanges).Days;
        var sinPlan = AllocateRisk(input.Slices, orphanRanges).Days;

        var exactos = 0;
        var parciales = 0;
        foreach (var plan in plans)
        {
            var match = input.Requests.FirstOrDefault(request => request.MatchedPlanId == plan.PlanId);
            if (match is null) continue;
            if (match.MatchedExact) exactos++;
            else parciales++;
        }

        return new FunnelEntry(
            Round(necesario),
            Round(planificadoRiesgo),
            Round(registradoRiesgo),
            Round(ejecutadoRiesgo),
            Round(planificadoTotal),
            Round(registradoTotal),
            Round(ejecutadoTotal),
            Round(cortado),
            Round(sinPlan),
            Round(disponible),
            plans.Count,
            exactos,
            parciales,
            plans.Count - exactos - parciales,
            exactRequests.Count,
            Round(coberturaRiesgo));
    }

    /// <summary>
    /// Suma el goce desde la trazabilidad del motor FIFO. Solo recorta el rango de la asignación
    /// al mes evaluado y a "hoy"; no vuelve a repartir días entre periodos.
    /// </summary>
    private static (decimal Risk, decimal Total) ExecutedFromTrace(
        IReadOnlyList<FunnelAllocation> allocations,
        DateOnly reportStart,
        DateOnly reportEnd,
        DateOnly today,
        DateOnly horizonEnd)
    {
        decimal risk = 0, total = 0;

        foreach (var allocation in allocations)
        {
            var start = allocation.AllocationStart > reportStart ? allocation.AllocationStart : reportStart;
            var end = allocation.AllocationEnd < today ? allocation.AllocationEnd : today;
            if (end > reportEnd) end = reportEnd;
            if (end < start) continue;

            var days = Math.Min(CalendarDays(start, end), allocation.Days);
            if (days <= 0) continue;

            total += days;
            if (allocation.Expiration is { } expiration
                && expiration >= reportStart
                && expiration <= horizonEnd)
            {
                risk += days;
            }
        }

        return (risk, total);
    }

    /// <summary>
    /// Reparte los rangos contra el saldo con vencimiento y devuelve los días que quedan antes del
    /// vencimiento (riesgo) más los que no alcanzaron a cubrirse (cortados).
    /// </summary>
    private static (decimal Days, decimal Cut) AllocateRisk(
        IReadOnlyList<FifoSlice> riskSlices,
        IReadOnlyList<(DateOnly Start, DateOnly End)> ranges,
        DateOnly? from = null)
    {
        if (riskSlices.Count == 0 || ranges.Count == 0) return (0, 0);

        var pool = FifoPool.Create(riskSlices);
        decimal days = 0, cut = 0;

        foreach (var (rangeStart, rangeEnd) in ranges)
        {
            // Para los indicadores del mes solo cuenta el tramo del plan/solicitud que cae desde
            // el inicio del período evaluado; lo anterior ya consumió saldo en meses previos.
            var start = from is { } floor && floor > rangeStart ? floor : rangeStart;
            if (rangeEnd < start) continue;

            var allocation = pool.Allocate(start, rangeEnd);
            days += allocation.Total;
            cut += allocation.NotCovered;
        }

        return (days, cut);
    }

    /// <summary>Une rangos solapados o contiguos para contar cobertura sin duplicar días.</summary>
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

    /// <summary>Recorta el rango de un plan/solicitud a los días que caen dentro del mes evaluado.</summary>
    private static (DateOnly Start, DateOnly End) MonthRange(
        DateOnly start,
        DateOnly end,
        DateOnly reportStart,
        DateOnly reportEnd) =>
        (start < reportStart ? reportStart : start,
         end > reportEnd ? reportEnd : end);

    /// <summary>Solo una solicitud aprobada cuenta como confirmada en BUK.</summary>
    private static bool IsApproved(string? status) =>
        string.Equals(status?.Trim(), "approved", StringComparison.OrdinalIgnoreCase);

    /// <summary>Días calendario del rango: las vacaciones incluyen sábados, domingos y feriados.</summary>
    private static decimal CalendarDays(DateOnly start, DateOnly end) =>
        end < start ? 0 : end.DayNumber - start.DayNumber + 1;

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
