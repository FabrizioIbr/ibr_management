using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

/// <summary>
/// Reparto de un Goce entre bolsas/periodos. El movimiento es el asiento; la asignación es el
/// detalle. Se usa para proyectar los movimientos cuando el Goce tiene varias bolsas.
/// </summary>
public sealed record VacationMovementAllocation(int MovementId, string Bag, string? Period, decimal Days);

/// <summary>
/// Fila del Histórico que debería existir si el libro de movimientos fuera la verdad. Se compara
/// contra <c>Vacaciones_LedgerFinal</c> para decidir si un colaborador está pendiente o mapeado.
/// </summary>
public sealed record VacationLedgerProjectionRow(
    string Period,
    string BagType,
    decimal Ganadas,
    decimal Tomadas,
    decimal Compensadas,
    decimal Adelantadas,
    decimal Vencidas,
    decimal Truncas,
    decimal Acumuladas,
    decimal Saldo);

/// <summary>
/// Proyecta <c>Vacaciones_Movimientos</c> a las columnas del Histórico (C4). Es la única traducción
/// que alimenta la comparación y la superposición, para que ambas usen exactamente la misma regla.
/// </summary>
public static class VacationLedgerProjector
{
    private const decimal Tolerance = 0.01m;

    public static IReadOnlyList<VacationLedgerProjectionRow> Build(
        IEnumerable<VacationMovement> movements,
        IEnumerable<VacationMovementAllocation>? allocations = null)
    {
        var allocationLookup = (allocations ?? [])
            .GroupBy(allocation => allocation.MovementId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var cells = new Dictionary<(string Period, string Bag, bool EsAcumulada), Cell>();

        foreach (var movement in movements)
        {
            if (!string.Equals(movement.State, VacationMovementState.Vigente, StringComparison.OrdinalIgnoreCase))
                continue;

            var isOpening = string.Equals(movement.ReferenceType, VacationMovementReference.Apertura,
                StringComparison.OrdinalIgnoreCase);

            foreach (var (bag, period, days, esAcumulada) in Expand(movement, allocationLookup))
            {
                if (string.IsNullOrWhiteSpace(bag)) continue;

                var key = (period ?? string.Empty, bag, esAcumulada);
                if (!cells.TryGetValue(key, out var cell))
                {
                    cell = new Cell();
                    cells[key] = cell;
                }

                Apply(cell, movement.Type, bag, days, esAcumulada, isOpening);
            }
        }

        var buckets = new Dictionary<(string Period, string BagType), Cell>();
        foreach (var ((period, bag, _), cell) in cells)
        {
            var targetBag = NormalizeBag(bag) switch
            {
                VacationMovementBag.Legales => VacationLedgerCategory.Legales,
                VacationMovementBag.LegalesVencidas => VacationLedgerCategory.LegalesVencidas,
                VacationMovementBag.LegalesVencidasAcumuladas => VacationLedgerCategory.LegalesVencidas,
                VacationMovementBag.Acumuladas => VacationLedgerCategory.LegalesAcumuladas,
                VacationMovementBag.Truncas => VacationLedgerCategory.Legales,
                VacationMovementBag.Adelantadas => VacationLedgerCategory.Legales,
                _ => null,
            };
            if (targetBag is null) continue;

            var key = (period, targetBag);
            if (!buckets.TryGetValue(key, out var target))
            {
                target = new Cell();
                buckets[key] = target;
            }

            Merge(target, cell, bag);
        }

        var rows = new List<VacationLedgerProjectionRow>(buckets.Count);
        foreach (var ((period, bagType), cell) in buckets)
        {
            var row = Project(period, bagType, cell);
            if (row.Ganadas == 0m
                && row.Tomadas == 0m
                && row.Compensadas == 0m
                && row.Adelantadas == 0m
                && row.Vencidas == 0m
                && row.Truncas == 0m
                && row.Acumuladas == 0m
                && row.Saldo == 0m)
            {
                continue;
            }

            rows.Add(row);
        }

        return rows
            .OrderBy(row => row.Period)
            .ThenBy(row => row.BagType)
            .ToList();
    }

    /// <summary>True cuando el Histórico vigente ya es idéntico a la proyección de movimientos.</summary>
    public static bool Matches(
        IReadOnlyList<VacationLedgerProjectionRow> projection,
        IEnumerable<VacationLedgerFinal> ledger)
    {
        var expected = projection.ToDictionary(
            row => (row.Period, NormalizeBag(row.BagType)),
            row => row);

        var actual = ledger
            .Where(row => row.IsCurrent && !IsEmpty(row) && !IsLedgerOnlyTruncas(row))
            .GroupBy(row => (row.Period, NormalizeBag(row.BagType)))
            .ToDictionary(group => group.Key, group => group.First());

        if (expected.Count != actual.Count) return false;

        foreach (var (key, row) in expected)
        {
            if (!actual.TryGetValue(key, out var ledgerRow)) return false;

            if (!Eq(row.Ganadas, ledgerRow.EarnedDays)
                || !Eq(row.Tomadas, ledgerRow.TakenDays)
                || !Eq(row.Compensadas, ledgerRow.CompensatedDays)
                || !Eq(row.Adelantadas, ledgerRow.AdvancedDays)
                || !Eq(row.Vencidas, ledgerRow.ExpiredDays)
                || !Eq(row.Acumuladas, ledgerRow.AccumulatedDays)
                || !Eq(row.Saldo + (row.BagType == VacationLedgerCategory.Legales ? ledgerRow.TruncatedDays : 0m), ledgerRow.PendingBalance))
            {
                return false;
            }
        }

        return true;
    }

    public static decimal SumSaldo(IEnumerable<VacationLedgerProjectionRow> rows) =>
        rows.Sum(row => row.Saldo);

    /// <summary>
    /// Fila estructural sin datos (por ejemplo, el periodo nuevo que se crea al cumplir el
    /// aniversario antes de que ApiBuk entregue sus primeras truncas). No debe considerarse un
    /// descuadre ni retirarse al superponer.
    /// </summary>
    public static bool IsEmpty(VacationLedgerFinal row) =>
        row.EarnedDays == 0m
        && row.TakenDays == 0m
        && row.CompensatedDays == 0m
        && row.AdvancedDays == 0m
        && row.ExpiredDays == 0m
        && row.TruncatedDays == 0m
        && row.AccumulatedDays == 0m
        && row.PendingBalance == 0m;

    private static bool IsLedgerOnlyTruncas(VacationLedgerFinal row) =>
        row.TruncatedDays != 0m
        && row.EarnedDays == 0m
        && row.TakenDays == 0m
        && row.CompensatedDays == 0m
        && row.AdvancedDays == 0m
        && row.ExpiredDays == 0m
        && row.AccumulatedDays == 0m;

    private static IEnumerable<(string? Bag, string? Period, decimal Days, bool EsAcumulada)> Expand(
        VacationMovement movement,
        IReadOnlyDictionary<int, List<VacationMovementAllocation>> allocations)
    {
        if ((movement.Type == VacationMovementType.Goce || movement.Type == VacationMovementType.Tomadas)
            && movement.Bag is null
            && allocations.TryGetValue(movement.Id, out var split)
            && split.Count > 0)
        {
            foreach (var allocation in split)
            {
                yield return (allocation.Bag, allocation.Period, allocation.Days, false);
            }

            yield break;
        }

        yield return (movement.Bag, movement.Period, movement.Days, movement.EsAcumulada);
    }

    private static void Apply(
        Cell cell,
        string type,
        string bag,
        decimal days,
        bool esAcumulada,
        bool isOpening)
    {
        var normalizedType = NormalizeType(type);
        var normalizedBag = NormalizeBag(bag);
        var amount = Math.Abs(days);

        if (normalizedType == VacationMovementType.Ganadas
            || normalizedType == VacationMovementType.Devengo)
        {
            cell.Ganadas += amount;
            cell.Saldo += amount;
        }
        else if (normalizedType == VacationMovementType.Ajuste)
        {
            if (isOpening) cell.Apertura += amount;
            else cell.Ganadas += amount;
            cell.Saldo += amount;
        }
        else if (normalizedType == VacationMovementType.Tomadas
                 || normalizedType == VacationMovementType.Goce)
        {
            cell.Tomadas += amount;
            if (normalizedBag == VacationMovementBag.Adelantadas)
                cell.Adelantadas += amount;
            cell.Saldo -= amount;
        }
        else if (normalizedType == VacationMovementType.Compensadas
                 || normalizedType == VacationMovementType.Compensacion)
        {
            cell.Compensadas += amount;
            cell.Saldo -= amount;
        }
        else if (normalizedType == VacationMovementType.Vencidas
                 || normalizedType == VacationMovementType.Vencimiento)
        {
            if (normalizedBag == VacationMovementBag.Legales)
            {
                cell.Vencidas += amount;
                cell.Saldo -= amount;
            }
            else if (esAcumulada && type == VacationMovementType.Vencimiento)
            {
                cell.Acumuladas += amount;
                cell.Saldo += amount;
            }
            else if (normalizedBag == VacationMovementBag.Acumuladas && esAcumulada)
            {
                cell.Acumuladas += amount;
                cell.Saldo += amount;
            }
            else
            {
                cell.Ganadas += amount;
                cell.Saldo += amount;
            }
        }
    }

    private static string NormalizeType(string type) => type switch
    {
        VacationMovementType.Devengo => VacationMovementType.Ganadas,
        VacationMovementType.Goce => VacationMovementType.Tomadas,
        VacationMovementType.Compensacion => VacationMovementType.Compensadas,
        VacationMovementType.Vencimiento => VacationMovementType.Vencidas,
        _ => type,
    };


    private static void Merge(Cell target, Cell source, string bag)
    {
        target.Ganadas += source.Ganadas;
        target.Apertura += source.Apertura;
        target.Tomadas += source.Tomadas;
        target.Compensadas += source.Compensadas;
        target.Vencidas += source.Vencidas;
        target.VencidasRecibidas += source.VencidasRecibidas;
        target.Truncas += source.Truncas;
        target.Acumuladas += source.Acumuladas;
        target.Saldo += source.Saldo;
    }

    private static VacationLedgerProjectionRow Project(string period, string bagType, Cell cell)
    {
        if (bagType == VacationLedgerCategory.LegalesVencidas)
        {
            var ganadas = cell.Ganadas + cell.Apertura + cell.VencidasRecibidas;
            return new VacationLedgerProjectionRow(
                period,
                bagType,
                Round(ganadas),
                Round(cell.Tomadas),
                Round(cell.Compensadas),
                Round(cell.Adelantadas),
                Round(cell.Vencidas),
                Round(cell.Truncas),
                Round(cell.Acumuladas),
                Round(ganadas - cell.Tomadas - cell.Compensadas + cell.Acumuladas));
        }

        if (bagType == VacationLedgerCategory.LegalesAcumuladas)
        {
            return new VacationLedgerProjectionRow(
                period,
                bagType,
                Round(cell.Ganadas + cell.Apertura),
                Round(cell.Tomadas),
                Round(cell.Compensadas),
                Round(cell.Adelantadas),
                Round(cell.Vencidas),
                Round(cell.Truncas),
                Round(cell.Acumuladas),
                Round(cell.Saldo));
        }

        var legalesGanadas = cell.Ganadas + cell.Apertura;
        return new VacationLedgerProjectionRow(
            period,
            bagType,
            Round(legalesGanadas),
            Round(cell.Tomadas),
            Round(cell.Compensadas),
            Round(cell.Adelantadas),
            Round(cell.Vencidas),
            Round(cell.Truncas),
            Round(cell.Acumuladas),
            Round(legalesGanadas - cell.Tomadas - cell.Compensadas - cell.Vencidas + cell.Truncas));
    }

    private static string NormalizeBag(string bag)
    {
        var trimmed = bag.Trim();
        return trimmed == VacationMovementBag.Adelantada
            ? VacationMovementBag.Adelantadas
            : trimmed;
    }

    private static decimal Round(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static bool Eq(decimal left, decimal right) =>
        Math.Abs(left - right) <= Tolerance;

    private sealed class Cell
    {
        public decimal Ganadas { get; set; }
        public decimal Apertura { get; set; }
        public decimal Tomadas { get; set; }
        public decimal Compensadas { get; set; }
        public decimal Adelantadas { get; set; }
        public decimal Vencidas { get; set; }
        public decimal VencidasRecibidas { get; set; }
        public decimal Truncas { get; set; }
        public decimal Acumuladas { get; set; }
        public decimal Saldo { get; set; }
    }
}


