namespace Ibr.Application.Vacations.Indicators;

/// <summary>
/// Saldo FIFO mutable: consume los días que vencen primero y deja al final los que no vencen.
/// Es la pieza que implementa el "corte por vencimiento": cuando un día cae después del
/// vencimiento del tramo que lo cubriría, ese tramo se descarta y el día no cuenta.
/// </summary>
public sealed class FifoPool
{
    private sealed class Slot(FifoSlice slice)
    {
        public decimal Days { get; set; } = slice.Days;
        public DateOnly? Expiration { get; } = slice.Expiration;
        public FifoSlice Source { get; } = slice;
        /// <summary>Fecha que limita el consumo; null = el tramo no caduca para el FIFO.</summary>
        public DateOnly? Cutoff { get; } = slice.IgnoreExpirationCutoff ? null : slice.Expiration;
    }

    private readonly List<Slot> _slots;

    private FifoPool(List<Slot> slots) => _slots = slots;

    /// <summary>Crea el pool con los tramos ordenados: primero lo que vence antes, al final lo que no vence.</summary>
    public static FifoPool Create(IEnumerable<FifoSlice> slices) =>
        new([.. slices
            .Where(slice => slice.Days > 0)
            .OrderBy(slice => slice.Expiration ?? DateOnly.MaxValue)
            .Select(slice => new Slot(slice))]);

    /// <summary>Días disponibles que vencen en algún momento (excluye los que no vencen).</summary>
    public decimal RemainingExpiring => _slots.Where(slot => slot.Expiration is not null).Sum(slot => slot.Days);

    /// <summary>Días disponibles que no vencen (Días Administrativos y similares).</summary>
    public decimal RemainingWithoutExpiration => _slots.Where(slot => slot.Expiration is null).Sum(slot => slot.Days);

    public decimal RemainingTotal => _slots.Sum(slot => slot.Days);

    /// <summary>Saldo disponible que vence dentro del mes indicado.</summary>
    public decimal RemainingIn(YearMonth month) =>
        _slots.Where(slot => slot.Expiration is { } expiration && YearMonth.Of(expiration) == month)
            .Sum(slot => slot.Days);

    /// <summary>
    /// Reparte los días calendario de <c>[start, end]</c> contra el pool, consumiéndolos.
    /// Los días posteriores al vencimiento del saldo que los cubriría quedan como "no cubiertos".
    /// </summary>
    public AllocationResult Allocate(DateOnly start, DateOnly end)
    {
        if (end < start) return AllocationResult.Empty;

        var byMonth = new Dictionary<YearMonth, decimal>();
        var trace = new List<FifoSliceAllocation>();
        decimal withoutExpiration = 0, notCovered = 0;

        for (var day = start; day <= end; day = day.AddDays(1))
        {
            // El saldo cuyo corte de consumo ya pasó no puede cubrir este día. Los vencidos
            // gestionables (Carry) y los acumulados por convenio usan Cutoff null: se consumen.
            while (_slots.Count > 0 && _slots[0].Cutoff is { } cutoffDay && cutoffDay < day)
            {
                _slots.RemoveAt(0);
            }

            if (_slots.Count == 0)
            {
                notCovered++;
                continue;
            }

            var head = _slots[0];
            var consumed = Math.Min(1m, head.Days);
            if (consumed > 0) trace.Add(new FifoSliceAllocation(head.Source, consumed));
            if (head.Expiration is { } cutoff)
            {
                var month = YearMonth.Of(cutoff);
                byMonth[month] = byMonth.GetValueOrDefault(month) + consumed;
            }
            else
            {
                withoutExpiration += consumed;
            }

            head.Days -= consumed;
            notCovered += 1m - consumed;
            if (head.Days <= 0) _slots.RemoveAt(0);
        }

        return new AllocationResult(byMonth, withoutExpiration, notCovered) { Trace = trace };
    }
}
