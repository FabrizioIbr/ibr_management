using Ibr.Application.Time;
using Ibr.Domain.Entities;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Motor FIFO de vacaciones con dos bolsas independientes:
/// <list type="bullet">
/// <item><b>Caja A (legales):</b> periodos normales. Solo la consumen solicitudes <c>legales</c>.</item>
/// <item><b>Caja B (legales vencidas):</b> periodos con definición 16 (o marcados vencidos por Buk).
/// Solo la consumen solicitudes <c>legales_vencidas</c>.</item>
/// </list>
/// La fila Def-16 nunca entra en la cadena normal: es la transferencia que Buk hace al vencer un periodo.
/// Los ajustes negativos y las compensaciones no son periodos: se informan aparte para que la UI los
/// muestre como diferencia, sin inventar días en los periodos reales.
/// </summary>
internal static class VacationFifoEngine
{
    /// <summary>Id de tipo de Buk usado como respaldo legado cuando no hay definición sincronizada.</summary>
    private const int BukVacationTypeLegales = 4;

    /// <summary>Id de tipo de Buk usado como respaldo legado cuando no hay definición sincronizada.</summary>
    private const int BukVacationTypeLegalesVencidas = 11;

    public static VacationFifoResult Compute(
        IEnumerable<VacationPeriod> periods,
        IEnumerable<VacationRequest> requests,
        IReadOnlyDictionary<int, VacationDefinition>? definitions,
        DateOnly asOf,
        DateOnly? cutoff = null,
        bool hasMasterLedger = false)
    {
        // A partir de la inyección maestra rige una sola cadena: prioritaria → normal → trunca.
        // Sin corte (instalaciones que aún no cargaron el Excel) se conserva el motor de dos cajas.
        if (cutoff is { } masterCutoff)
        {
            return ComputeMasterChain(periods, requests, definitions, masterCutoff, hasMasterLedger);
        }

        var slots = new List<Slot>();
        decimal normalGenerated = 0, vencidaGenerated = 0;
        decimal normalAdjustments = 0, vencidaAdjustments = 0;
        var normalAdjustmentRows = new List<Adjustment>();
        var vencidaAdjustmentRows = new List<Adjustment>();

        foreach (var period in periods)
        {
            var esVencida = IsVencidaPeriod(period, definitions);
            var esAjuste = period.EarnedDays < 0 || period.Compensated;

            if (period.EarnedDays != 0)
            {
                if (esVencida) vencidaGenerated += period.EarnedDays;
                else normalGenerated += period.EarnedDays;
            }

            if (period.Compensated && period.EarnedDays > 0)
            {
                // Buk pagó/compensó estos días: se consumen de la cadena desde su periodo,
                // no se restan al final (eso castigaría periodos equivocados).
                var adjustment = new Adjustment(period.PeriodStartDate, period.EarnedDays, "ajuste_compensado");
                if (esVencida)
                {
                    vencidaAdjustmentRows.Add(adjustment);
                    vencidaAdjustments -= period.EarnedDays;
                }
                else
                {
                    normalAdjustmentRows.Add(adjustment);
                    normalAdjustments -= period.EarnedDays;
                }
            }
            else if (period.EarnedDays < 0)
            {
                // Ajuste de RRHH (CAD/compensación): resta saldo desde su fecha, sin ser un periodo FIFO.
                var adjustment = new Adjustment(period.PeriodStartDate, -period.EarnedDays, "ajuste_cad");
                if (esVencida)
                {
                    vencidaAdjustmentRows.Add(adjustment);
                    vencidaAdjustments += period.EarnedDays;
                }
                else
                {
                    normalAdjustmentRows.Add(adjustment);
                    normalAdjustments += period.EarnedDays;
                }
            }

            slots.Add(new Slot(period, esVencida, esAjuste));
        }

        var normalSlots = slots
            .Where(slot => !slot.EsAjuste && !slot.EsVencida && slot.Period.EarnedDays > 0)
            .OrderBy(slot => slot.Period.PeriodStartDate)
            .ThenBy(slot => slot.Period.PeriodEndDate)
            .ToList();
        var vencidaSlots = slots
            .Where(slot => !slot.EsAjuste && slot.EsVencida && slot.Period.EarnedDays > 0)
            .OrderBy(slot => slot.Period.PeriodStartDate)
            .ThenBy(slot => slot.Period.PeriodEndDate)
            .ToList();

        var normalRequests = new List<VacationRequest>();
        var vencidaRequests = new List<VacationRequest>();
        decimal normalReturns = 0, vencidaReturns = 0;
        var allocationDrafts = new List<AllocationDraft>();
        var adjustmentDrafts = new List<AdjustmentDraft>();

        foreach (var request in requests.Where(ConsumesBalance))
        {
            var esVencida = IsVencidaRequest(request, definitions);
            if (request.CalendarDays < 0)
            {
                // Una solicitud negativa devuelve días al saldo; no se trata como periodo.
                if (esVencida) vencidaReturns += -request.CalendarDays;
                else normalReturns += -request.CalendarDays;
                continue;
            }

            if (request.CalendarDays == 0) continue;
            (esVencida ? vencidaRequests : normalRequests).Add(request);
        }

        var unallocated = AllocateNormal(normalSlots, normalRequests, allocationDrafts);
        unallocated += AllocateVencidas(vencidaSlots, vencidaRequests, allocationDrafts);
        ApplyAdjustments(normalSlots, normalAdjustmentRows, adjustmentDrafts);
        ApplyAdjustments(vencidaSlots, vencidaAdjustmentRows, adjustmentDrafts);

        decimal normalAvailable = normalReturns, vencidaAvailable = vencidaReturns, normalExpired = 0;
        foreach (var slot in slots)
        {
            if (slot.EsAjuste || slot.EsVencida) continue;
            if (slot.Remaining <= 0) continue;

            if (EffectiveExpiration(slot.Period) is { } expiration && expiration < asOf)
            {
                // El remanente de un periodo normal vencido ya fue transferido a Def-16 por Buk.
                // No se vuelve a mostrar como vencido para no duplicar la Caja B.
                normalExpired += slot.Remaining;
            }
            else
            {
                normalAvailable += slot.Remaining;
            }
        }

        foreach (var slot in vencidaSlots)
        {
            if (slot.Remaining > 0) vencidaAvailable += slot.Remaining;
        }

        return new VacationFifoResult(
            [.. slots.Select(slot => new VacationFifoPeriodResult(
                slot.Period,
                slot.EsVencida,
                slot.EsAjuste,
                slot.Consumed,
                slot.Remaining,
                !slot.EsAjuste
                    && !slot.EsVencida
                    && EffectiveExpiration(slot.Period) is { } expiration
                    && expiration < asOf))],
            normalGenerated,
            vencidaGenerated,
            normalAvailable,
            vencidaAvailable,
            normalExpired,
            normalAdjustments,
            vencidaAdjustments,
            unallocated,
            BuildAllocations(allocationDrafts, adjustmentDrafts));
    }

    /// <summary>
    /// Cadena maestra: consume estrictamente prioritaria → normal → trunca. Cuando el empleado
    /// tiene filas con <c>Origen='master'</c>, solo esas filas forman el ledger (las de Buk quedan
    /// históricas); si no las tiene, se usan las filas de Buk. Solo entran solicitudes posteriores
    /// al corte: las anteriores ya están reflejadas en el saldo inyectado.
    /// </summary>
    private static VacationFifoResult ComputeMasterChain(
        IEnumerable<VacationPeriod> periods,
        IEnumerable<VacationRequest> requests,
        IReadOnlyDictionary<int, VacationDefinition>? definitions,
        DateOnly cutoff,
        bool hasMasterLedger)
    {
        var periodList = periods.ToList();
        var masterPeriods = periodList
            .Where(period => string.Equals(period.Origin, VacationPeriodOrigin.Master, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var source = masterPeriods.Count > 0
            ? masterPeriods
            : hasMasterLedger
                ? []
                : periodList.Where(period =>
                    !string.Equals(period.Origin, VacationPeriodOrigin.Master, StringComparison.OrdinalIgnoreCase)).ToList();

        var slots = source
            .Where(period => period.EarnedDays > 0 && !period.Compensated)
            .Select(period => new MasterSlot(period, MasterBag(period, definitions)))
            .Where(slot => slot.Bag is not null)
            .OrderBy(slot => BagOrder(slot.Bag!))
            .ThenBy(slot => slot.Period.PeriodStartDate)
            .ThenBy(slot => slot.Period.PeriodEndDate)
            .ToList();

        var drafts = new List<MasterAllocationDraft>();
        decimal unallocated = 0;
        decimal returns = 0;

        foreach (var request in requests
                     .Where(ConsumesBalance)
                     .Where(request => IsAfterCutoff(request, cutoff))
                     .OrderBy(request => request.StartDate)
                     .ThenBy(request => request.VacationId))
        {
            if (request.CalendarDays < 0)
            {
                returns += -request.CalendarDays;
                continue;
            }

            if (request.CalendarDays == 0) continue;

            var pending = request.CalendarDays;
            foreach (var bag in MasterBagOrder)
            {
                if (pending <= 0) break;

                foreach (var slot in slots.Where(candidate =>
                             candidate.Bag == bag
                             && candidate.Remaining > 0
                             && candidate.Period.PeriodStartDate <= request.EndDate))
                {
                    if (pending <= 0) break;

                    var take = Math.Min(pending, slot.Remaining);
                    slot.Remaining -= take;
                    slot.Consumed += take;
                    drafts.Add(new MasterAllocationDraft(request, slot, request.StartDate, request.EndDate, take));
                    pending -= take;
                }
            }

            if (pending > 0) unallocated += pending;
        }

        var allocations = new List<VacationFifoAllocation>();
        foreach (var group in drafts.GroupBy(draft => draft.Request))
        {
            var assigned = group.Sum(draft => draft.Days);
            var isSplit = group.Select(draft => draft.Slot).Distinct().Count() > 1;
            foreach (var draft in group)
            {
                allocations.Add(new VacationFifoAllocation(
                    draft.Request,
                    draft.Slot.Period,
                    draft.StartDate,
                    draft.EndDate,
                    draft.Days,
                    isSplit,
                    assigned - draft.Days));
            }
        }

        var periodResults = source.Select(period =>
        {
            var slot = slots.FirstOrDefault(candidate => ReferenceEquals(candidate.Period, period));
            return new VacationFifoPeriodResult(
                period,
                slot?.Bag == VacationBagType.Priority,
                EsAjuste: false,
                Consumed: slot?.Consumed ?? 0,
                Remaining: slot?.Remaining ?? 0,
                IsExpiredAtAsOf: false);
        }).ToList();

        var priorityRemaining = slots.Where(slot => slot.Bag == VacationBagType.Priority).Sum(slot => slot.Remaining);
        var normalRemaining = slots.Where(slot => slot.Bag == VacationBagType.Normal).Sum(slot => slot.Remaining);
        var truncaRemaining = slots.Where(slot => slot.Bag == VacationBagType.Truncated).Sum(slot => slot.Remaining);

        return new VacationFifoResult(
            periodResults,
            normalGenerated: slots
                .Where(slot => slot.Bag == VacationBagType.Normal || slot.Bag == VacationBagType.Truncated)
                .Sum(slot => slot.Period.EarnedDays),
            vencidaGenerated: slots
                .Where(slot => slot.Bag == VacationBagType.Priority)
                .Sum(slot => slot.Period.EarnedDays),
            normalAvailable: normalRemaining + truncaRemaining + returns,
            vencidaAvailable: priorityRemaining,
            normalExpiredRemaining: 0,
            normalAdjustments: 0,
            vencidaAdjustments: 0,
            unallocated: unallocated,
            allocations: allocations);
    }

    private static readonly string[] MasterBagOrder =
        [VacationBagType.Priority, VacationBagType.Normal, VacationBagType.Truncated];

    private static int BagOrder(string bag) => bag switch
    {
        VacationBagType.Priority => 0,
        VacationBagType.Normal => 1,
        VacationBagType.Truncated => 2,
        _ => 3
    };

    /// <summary>Bolsa de una fila del ledger maestro; null para compras (no son días disponibles).</summary>
    private static string? MasterBag(
        VacationPeriod period,
        IReadOnlyDictionary<int, VacationDefinition>? definitions)
    {
        var bag = period.BagType?.Trim().ToLowerInvariant();
        if (bag is VacationBagType.Priority or VacationBagType.Normal or VacationBagType.Truncated) return bag;
        if (bag == VacationBagType.Purchase) return null;

        // Compatibilidad: filas antiguas (Origen=api) sin TipoBolsa se clasifican como antes.
        return IsVencidaPeriod(period, definitions) ? VacationBagType.Priority : VacationBagType.Normal;
    }

    /// <summary>True si la solicitud es posterior al corte por inicio o por fecha de creación.</summary>
    private static bool IsAfterCutoff(VacationRequest request, DateOnly cutoff) =>
        request.StartDate > cutoff
        || (request.RequestedAt is { } requestedAt && requestedAt.PeruDate() > cutoff);

    private sealed class MasterSlot(VacationPeriod period, string? bag)
    {
        public VacationPeriod Period { get; } = period;
        public string? Bag { get; } = bag;
        public decimal Remaining { get; set; } = period.EarnedDays;
        public decimal Consumed { get; set; }
    }

    private sealed record MasterAllocationDraft(
        VacationRequest Request,
        MasterSlot Slot,
        DateOnly StartDate,
        DateOnly EndDate,
        decimal Days);

    /// <summary>Periodo de la Caja B: definición 16 o una definición que Buk marca como vencida.</summary>
    public static bool IsVencidaPeriod(
        VacationPeriod period,
        IReadOnlyDictionary<int, VacationDefinition>? definitions)
    {
        if (period.VacationDefinitionId == VacationDefinition.DefinicionLegalesVencidasId) return true;
        return period.VacationDefinitionId is { } definitionId
               && definitions?.GetValueOrDefault(definitionId)?.EsVencidasPorBuk == true;
    }

    /// <summary>Piso de regularización: ningún devengo normal vence antes del 30/04/2026.</summary>
    private static readonly DateOnly PisoRegularizacion = new(2026, 4, 30);

    /// <summary>
    /// Vencimiento efectivo de un periodo normal:
    /// <c>max(earned_at + 12 meses, 2026-04-30)</c>. Si Buk ya envía fecha, esa manda.
    /// Un periodo proporcional sin fecha no se transfiere.
    /// </summary>
    public static DateOnly? EffectiveExpiration(VacationPeriod period)
    {
        if (period.ExpirationDate is { } explicitExpiration) return explicitExpiration;
        if (period.IsProportional == true) return null;
        if (period.EarnedAt is not { } earnedAt) return null;

        var rule = earnedAt.AddMonths(12);
        return rule > PisoRegularizacion ? rule : PisoRegularizacion;
    }

    /// <summary>
    /// Tipo real de la solicitud: se resuelve por JOIN con <c>Vacaciones_Definitions</c> usando
    /// <c>VacationTypeID</c>. El id conocido de Buk queda solo como respaldo legado.
    /// </summary>
    public static bool IsVencidaRequest(
        VacationRequest request,
        IReadOnlyDictionary<int, VacationDefinition>? definitions = null)
    {
        if (request.VacationTypeId is { } typeId)
        {
            if (definitions?.GetValueOrDefault(typeId) is { } definition)
            {
                return definition.EsVencidasPorBuk;
            }

            return typeId == BukVacationTypeLegalesVencidas;
        }

        return false;
    }

    private static bool ConsumesBalance(VacationRequest request) =>
        string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase)
        && request.RequiereAuditoria != true;

    /// <summary>
    /// Reparte las solicitudes normales día a día: un día posterior al vencimiento de un periodo
    /// salta ese periodo y consume el siguiente. Así una solicitud que cruza el vencimiento se
    /// parte sin forzar el saldo total.
    /// </summary>
    private static decimal AllocateNormal(
        List<Slot> slots,
        List<VacationRequest> requests,
        List<AllocationDraft> drafts)
    {
        decimal unallocated = 0;

        foreach (var request in requests.OrderBy(request => request.StartDate).ThenBy(request => request.VacationId))
        {
            var span = Math.Max(1, request.EndDate.DayNumber - request.StartDate.DayNumber + 1);
            var toAllocate = Math.Min(request.CalendarDays, span);
            decimal allocated = 0;

            for (var day = request.StartDate; day <= request.EndDate && allocated < toAllocate; day = day.AddDays(1))
            {
                var dayCapacity = Math.Min(1m, toAllocate - allocated);
                var dayRemaining = dayCapacity;
                while (dayRemaining > 0m)
                {
                    var slot = FirstAvailable(slots, day, request.EndDate);
                    if (slot is null)
                    {
                        unallocated += dayRemaining;
                        allocated += dayRemaining;
                        dayRemaining = 0m;
                        continue;
                    }

                    var take = Math.Min(dayRemaining, slot.Remaining);
                    slot.Remaining -= take;
                    slot.Consumed += take;
                    AddDraft(drafts, request, slot, day, take);
                    allocated += take;
                    dayRemaining -= take;
                }
            }

            // Si Buk reporta más días que el rango calendario, el excedente se consume FIFO.
            var extra = request.CalendarDays - allocated;
            while (extra > 0)
            {
                var slot = slots.FirstOrDefault(candidate =>
                    candidate.Remaining > 0
                    && candidate.Period.PeriodStartDate <= request.EndDate
                    && (EffectiveExpiration(candidate.Period) is null || EffectiveExpiration(candidate.Period) >= request.EndDate));
                if (slot is null)
                {
                    unallocated += extra;
                    break;
                }

                var take = Math.Min(extra, slot.Remaining);
                slot.Remaining -= take;
                slot.Consumed += take;
                AddDraft(drafts, request, slot, request.EndDate, take);
                extra -= take;
            }
        }

        return unallocated;
    }

    private static Slot? FirstAvailable(List<Slot> slots, DateOnly day, DateOnly requestEnd) =>
        slots.FirstOrDefault(slot =>
            slot.Remaining > 0
            && slot.Period.PeriodStartDate <= day
            && slot.Period.PeriodStartDate <= requestEnd
            && (EffectiveExpiration(slot.Period) is null || EffectiveExpiration(slot.Period) >= day));

    private static decimal AllocateVencidas(
        List<Slot> slots,
        List<VacationRequest> requests,
        List<AllocationDraft> drafts)
    {
        decimal unallocated = 0;

        foreach (var request in requests.OrderBy(request => request.StartDate).ThenBy(request => request.VacationId))
        {
            var pending = request.CalendarDays;
            foreach (var slot in slots)
            {
                if (pending <= 0) break;
                if (slot.Remaining <= 0) continue;
                if (slot.Period.PeriodStartDate > request.EndDate) continue;

                var take = Math.Min(pending, slot.Remaining);
                slot.Remaining -= take;
                slot.Consumed += take;
                AddDraft(drafts, request, slot, request.StartDate, take);
                pending -= take;
            }

            if (pending > 0) unallocated += pending;
        }

        return unallocated;
    }

    private static void AddDraft(
        List<AllocationDraft> drafts,
        VacationRequest request,
        Slot slot,
        DateOnly date,
        decimal days)
    {
        if (days <= 0) return;

        var existing = drafts.FirstOrDefault(candidate =>
            ReferenceEquals(candidate.Request, request) && ReferenceEquals(candidate.Slot, slot));
        if (existing is null)
        {
            drafts.Add(new AllocationDraft(request, slot, date, date, days));
            return;
        }

        existing.StartDate = date < existing.StartDate ? date : existing.StartDate;
        existing.EndDate = date > existing.EndDate ? date : existing.EndDate;
        existing.Days += days;
    }

    private static IReadOnlyList<VacationFifoAllocation> BuildAllocations(
        List<AllocationDraft> drafts,
        List<AdjustmentDraft> adjustmentDrafts)
    {
        var allocations = new List<VacationFifoAllocation>();
        foreach (var group in drafts.GroupBy(draft => draft.Request))
        {
            var assigned = group.Sum(draft => draft.Days);
            var isSplit = group.Select(draft => draft.Slot).Distinct().Count() > 1;
            foreach (var draft in group)
            {
                allocations.Add(new VacationFifoAllocation(
                    draft.Request,
                    draft.Slot.Period,
                    draft.StartDate,
                    draft.EndDate,
                    draft.Days,
                    isSplit,
                    assigned - draft.Days));
            }
        }

        foreach (var draft in adjustmentDrafts)
        {
            allocations.Add(new VacationFifoAllocation(
                null,
                draft.Slot.Period,
                draft.StartDate,
                draft.EndDate,
                draft.Days,
                false,
                0,
                draft.Kind));
        }

        return [.. allocations
            .OrderBy(allocation => allocation.Request?.StartDate ?? allocation.StartDate)
            .ThenBy(allocation => allocation.Request?.VacationId ?? 0)
            .ThenBy(allocation => allocation.Period.PeriodStartDate)];
    }

    /// <summary>
    /// Consume un ajuste (negativo o compensado) de la cadena FIFO desde la fecha de su periodo.
    /// Así un CAD de un periodo antiguo se descuenta de lo ya vencido, y uno del periodo vigente
    /// descuenta el saldo actual, sin inventar días ni castigar periodos ajenos.
    /// </summary>
    private static void ApplyAdjustments(
        List<Slot> slots,
        List<Adjustment> adjustments,
        List<AdjustmentDraft> drafts)
    {
        foreach (var adjustment in adjustments.OrderBy(row => row.StartDate))
        {
            var pending = adjustment.Days;
            if (pending <= 0) continue;

            var eligible = slots
                .Where(slot => slot.Remaining > 0 && slot.Period.PeriodStartDate >= adjustment.StartDate)
                .OrderBy(slot => slot.Period.PeriodStartDate)
                .ThenBy(slot => slot.Period.PeriodEndDate)
                .ToList();

            // Si el ajuste es anterior al primer periodo (o no hay periodo posterior), se aplica FIFO.
            if (eligible.Count == 0)
            {
                eligible = slots
                    .Where(slot => slot.Remaining > 0)
                    .OrderBy(slot => slot.Period.PeriodStartDate)
                    .ThenBy(slot => slot.Period.PeriodEndDate)
                    .ToList();
            }

            foreach (var slot in eligible)
            {
                if (pending <= 0) break;
                var take = Math.Min(pending, slot.Remaining);
                slot.Remaining -= take;
                slot.Consumed += take;
                AddAdjustmentDraft(drafts, slot, adjustment.StartDate, adjustment.Kind, take);
                pending -= take;
            }
        }
    }

    private static void AddAdjustmentDraft(
        List<AdjustmentDraft> drafts,
        Slot slot,
        DateOnly date,
        string kind,
        decimal days)
    {
        if (days <= 0) return;

        var existing = drafts.FirstOrDefault(candidate =>
            ReferenceEquals(candidate.Slot, slot) && candidate.Kind == kind);
        if (existing is null)
        {
            drafts.Add(new AdjustmentDraft(slot, date, date, kind, days));
            return;
        }

        existing.StartDate = date < existing.StartDate ? date : existing.StartDate;
        existing.EndDate = date > existing.EndDate ? date : existing.EndDate;
        existing.Days += days;
    }

    private sealed record Adjustment(DateOnly StartDate, decimal Days, string Kind);

    private sealed class AllocationDraft(
        VacationRequest request,
        Slot slot,
        DateOnly startDate,
        DateOnly endDate,
        decimal days)
    {
        public VacationRequest Request { get; } = request;
        public Slot Slot { get; } = slot;
        public DateOnly StartDate { get; set; } = startDate;
        public DateOnly EndDate { get; set; } = endDate;
        public decimal Days { get; set; } = days;
    }

    private sealed class AdjustmentDraft(
        Slot slot,
        DateOnly startDate,
        DateOnly endDate,
        string kind,
        decimal days)
    {
        public Slot Slot { get; } = slot;
        public DateOnly StartDate { get; set; } = startDate;
        public DateOnly EndDate { get; set; } = endDate;
        public string Kind { get; } = kind;
        public decimal Days { get; set; } = days;
    }

    private sealed class Slot(VacationPeriod period, bool esVencida, bool esAjuste)
    {
        public VacationPeriod Period { get; } = period;
        public bool EsVencida { get; } = esVencida;
        public bool EsAjuste { get; } = esAjuste;
        public decimal Remaining { get; set; } = period.EarnedDays > 0 ? period.EarnedDays : 0;
        public decimal Consumed { get; set; }
    }
}

internal sealed record VacationFifoPeriodResult(
    VacationPeriod Period,
    bool EsVencida,
    bool EsAjuste,
    decimal Consumed,
    decimal Remaining,
    bool IsExpiredAtAsOf);

/// <summary>Asignación real de días de una solicitud a un periodo. Es la unidad auditable del FIFO.</summary>
internal sealed record VacationFifoAllocation(
    VacationRequest? Request,
    VacationPeriod Period,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days,
    bool EsPartida,
    decimal DiasOtrosPeriodos,
    string? TipoAjuste = null);

internal sealed class VacationFifoResult(
    IReadOnlyList<VacationFifoPeriodResult> periods,
    decimal normalGenerated,
    decimal vencidaGenerated,
    decimal normalAvailable,
    decimal vencidaAvailable,
    decimal normalExpiredRemaining,
    decimal normalAdjustments,
    decimal vencidaAdjustments,
    decimal unallocated,
    IReadOnlyList<VacationFifoAllocation> allocations)
{
    public IReadOnlyList<VacationFifoPeriodResult> Periods { get; } = periods;

    /// <summary>Trazabilidad exacta: una fila por solicitud y periodo consumido.</summary>
    public IReadOnlyList<VacationFifoAllocation> Allocations { get; } = allocations;

    public decimal NormalGenerated { get; } = normalGenerated;

    public decimal VencidaGenerated { get; } = vencidaGenerated;

    public decimal NormalAvailable { get; } = normalAvailable;

    public decimal VencidaAvailable { get; } = vencidaAvailable;

    /// <summary>Remanente de periodos normales ya vencidos; su valor real vive en la Caja B (Def-16).</summary>
    public decimal NormalExpiredRemaining { get; } = normalExpiredRemaining;

    public decimal NormalAdjustments { get; } = normalAdjustments;

    public decimal VencidaAdjustments { get; } = vencidaAdjustments;

    /// <summary>Días que ninguna bolsa pudo cubrir (descuadre de datos, para alertar en UI).</summary>
    public decimal Unallocated { get; } = unallocated;

    /// <summary>Saldo neto de la Caja A: no incluye Def-16 ni remanentes de periodos vencidos.</summary>
    public decimal NormalNet => Math.Max(0, NormalAvailable);

    /// <summary>Saldo neto de la Caja B: exactamente los días vencidos que Buk mantiene.</summary>
    public decimal VencidaNet => Math.Max(0, VencidaAvailable);

    public decimal Generated => NormalGenerated + VencidaGenerated;

    public decimal Consumed => Periods.Sum(period => period.Consumed);

    public decimal Pending => NormalNet + VencidaNet;
}
