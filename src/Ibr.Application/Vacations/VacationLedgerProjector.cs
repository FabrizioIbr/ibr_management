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
/// Convención de signos: derechos y entradas positivos; goce, compensación y salidas negativos.
/// Los reversos son contrapartidas con signo opuesto y se suman (no se excluye el original).
/// </summary>
public static class VacationLedgerProjector
{
    private const decimal Tolerance = 0.01m;

    public static IReadOnlyList<VacationLedgerProjectionRow> Build(
        IEnumerable<VacationMovement> movements,
        IEnumerable<VacationMovementAllocation>? allocations = null)
    {
        ArgumentNullException.ThrowIfNull(movements);

        var views = movements
            .Where(movement => !RequiresReview(movement))
            .Select(movement => new MovementView(
                movement.Id,
                movement.Type,
                movement.Bag,
                movement.Period,
                NormalizeLegacySign(movement.Type, movement.Bag, movement.Days),
                movement.EsAcumulada,
                IsOpening(movement.ReferenceType),
                IsActive(movement.State),
                movement.SourceRecordKey,
                movement.ReferenceType,
                ClassificationBag: null,
                AccumulatedEvidence: 0m));

        return BuildCore(views, allocations);
    }

    /// <summary>
    /// Proyección desde contratos puros (con vínculo/reverso/evidencia) para la contabilidad nueva,
    /// sin obligar a que la entidad persistida ya tenga esas columnas.
    /// </summary>
    public static IReadOnlyList<VacationLedgerProjectionRow> Build(
        IEnumerable<VacationLedgerEntry> entries,
        IEnumerable<VacationMovementAllocation>? allocations = null)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var list = entries.ToList();
        var byId = list.Where(entry => entry.Id != 0).ToDictionary(entry => entry.Id);

        var views = list
            .Where(entry => !RequiresReview(entry))
            .Select(entry => new MovementView(
                entry.Id,
                entry.Type,
                entry.Bag,
                entry.Period,
                NormalizeEntryDays(entry, byId),
                entry.EsAcumulada,
                IsOpening(entry.ReferenceType),
                entry.IsActive,
                entry.SourceRecordKey,
                entry.ReferenceType,
                entry.ClassificationBag,
                entry.AccumulatedEvidence));

        return BuildCore(views, allocations);
    }

    private static IReadOnlyList<VacationLedgerProjectionRow> BuildCore(
        IEnumerable<MovementView> movements,
        IEnumerable<VacationMovementAllocation>? allocations)
    {
        var allocationLookup = (allocations ?? [])
            .GroupBy(allocation => allocation.MovementId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var cells = new Dictionary<(string Period, string Bag, bool EsAcumulada), Cell>();

        foreach (var movement in movements)
        {
            if (!movement.IsActive) continue;

            var expanded = Expand(movement, allocationLookup).ToList();
            for (var index = 0; index < expanded.Count; index++)
            {
                var (bag, period, days, esAcumulada) = expanded[index];
                if (string.IsNullOrWhiteSpace(bag)) continue;

                var key = (period ?? string.Empty, bag, esAcumulada);
                if (!cells.TryGetValue(key, out var cell))
                {
                    cell = new Cell();
                    cells[key] = cell;
                }

                var evidence = index == 0 ? movement.AccumulatedEvidence : 0m;
                Apply(cell, movement.Type, bag, days, esAcumulada, movement.IsOpening,
                    movement.ReferenceType, movement.SourceRecordKey, evidence);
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
            .Where(row => row.IsCurrent && !IsEmpty(row)
                && (!IsLedgerOnlyTruncas(row)
                    || (expected.TryGetValue((row.Period, NormalizeBag(row.BagType)), out var projected)
                        && projected.Truncas != 0m)))
            .GroupBy(row => (row.Period, NormalizeBag(row.BagType)))
            .ToDictionary(group => group.Key, group => group.First());

        if (expected.Count != actual.Count) return false;

        foreach (var (key, row) in expected)
        {
            if (!actual.TryGetValue(key, out var ledgerRow)) return false;

            // Compatibilidad con el Histórico histórico: cuando el libro todavía no proyecta
            // Truncas, la columna C4 sigue siendo la evidencia de esas truncas. Si el libro ya las
            // proyecta, no se vuelven a sumar (evita doble conteo).
            var legacyTruncas = row.Truncas == 0m ? ledgerRow.TruncatedDays : 0m;

            if (!Eq(row.Ganadas, ledgerRow.EarnedDays)
                || !Eq(row.Tomadas, ledgerRow.TakenDays)
                || !Eq(row.Compensadas, ledgerRow.CompensatedDays)
                || !Eq(row.Adelantadas, ledgerRow.AdvancedDays)
                || !Eq(row.Vencidas, ledgerRow.ExpiredDays)
                || !Eq(row.Acumuladas, ledgerRow.AccumulatedDays)
                || !Eq(row.Saldo + (row.BagType == VacationLedgerCategory.Legales ? legacyTruncas : 0m), ledgerRow.PendingBalance))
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
        MovementView movement,
        IReadOnlyDictionary<int, List<VacationMovementAllocation>> allocations)
    {
        if ((movement.Type == VacationMovementType.Goce || movement.Type == VacationMovementType.Tomadas)
            && movement.Bag is null
            && allocations.TryGetValue(movement.Id, out var split)
            && split.Count > 0)
        {
            // Las asignaciones guardan la magnitud (siempre positiva); el signo lo impone el
            // asiento de goce (negativo en consumo, positivo en su reverso).
            var sign = movement.Days < 0m ? -1m : 1m;
            foreach (var allocation in split)
            {
                var bag = UseClassification(movement.ClassificationBag, allocation.Bag);
                yield return (bag, allocation.Period, sign * Math.Abs(allocation.Days), false);
            }

            yield break;
        }

        yield return (UseClassification(movement.ClassificationBag, movement.Bag),
            movement.Period, movement.Days, movement.EsAcumulada);
    }

    private static void Apply(
        Cell cell,
        string type,
        string bag,
        decimal days,
        bool esAcumulada,
        bool isOpening,
        string? referenceType,
        string? sourceRecordKey,
        decimal accumulatedEvidence)
    {
        var normalizedType = NormalizeType(type);
        var normalizedBag = NormalizeBag(bag);
        cell.EvidenceAcumuladas += accumulatedEvidence;

        // Un convenio de acumulación protege días ya vencidos: refleja Acumuladas pero no crea ni
        // reduce saldo. No debe reutilizar la rama de vencimiento, que sí mueve el pendiente.
        if (normalizedType == VacationMovementType.Vencidas
            && string.Equals(referenceType, "Convenio", StringComparison.OrdinalIgnoreCase))
        {
            // Solo informa días protegidos: no reemplaza Ganadas ni entra en la fórmula del saldo.
            cell.AcumuladasConvenio += days;
            return;
        }

        if (normalizedType == VacationMovementType.Ganadas
            || normalizedType == VacationMovementType.Devengo)
        {
            cell.Ganadas += days;
            cell.Saldo += days;
        }
        else if (normalizedType == VacationMovementType.Ajuste)
        {
            // El ajuste conserva su signo: positivo suma derecho, negativo lo reduce.
            if (isOpening)
            {
                if (IsComponent(sourceRecordKey, VacationOpeningComponent.Truncas))
                    cell.Truncas += days;
                else if (IsComponent(sourceRecordKey, VacationOpeningComponent.Goce)
                         || IsComponent(sourceRecordKey, VacationOpeningComponent.GoceMacro)
                         || IsComponent(sourceRecordKey, VacationOpeningComponent.GoceSolicitud))
                    cell.Tomadas += -days;
                else if (IsComponent(sourceRecordKey, VacationOpeningComponent.Compensaciones))
                    cell.Compensadas += -days;
                else
                    cell.Apertura += days;
            }
            else
            {
                cell.Ganadas += days;
            }

            cell.Saldo += days;
        }
        else if (normalizedType == VacationMovementType.Tomadas
                 || normalizedType == VacationMovementType.Goce)
        {
            // Days es negativo en el consumo; la columna muestra el valor positivo.
            var consumed = -days;
            cell.Tomadas += consumed;
            if (normalizedBag == VacationMovementBag.Adelantadas)
                cell.Adelantadas += consumed;
            cell.Saldo += days;
        }
        else if (normalizedType == VacationMovementType.Compensadas
                 || normalizedType == VacationMovementType.Compensacion)
        {
            cell.Compensadas += -days;
            cell.Saldo += days;
        }
        else if (normalizedType == VacationMovementType.Vencidas
                 || normalizedType == VacationMovementType.Vencimiento)
        {
            if (normalizedBag == VacationMovementBag.Legales)
            {
                cell.Vencidas += -days;
                cell.Saldo += days;
            }
            else if (esAcumulada && type == VacationMovementType.Vencimiento)
            {
                cell.Acumuladas += days;
                cell.Saldo += days;
            }
            else if ((normalizedBag == VacationMovementBag.Acumuladas
                      || normalizedBag == VacationMovementBag.LegalesVencidasAcumuladas)
                     && esAcumulada)
            {
                cell.Acumuladas += days;
                cell.Saldo += days;
            }
            else
            {
                cell.Ganadas += days;
                cell.Saldo += days;
            }
        }
        else if (normalizedType == VacationMovementType.Truncas)
        {
            cell.Truncas += days;
            cell.Saldo += days;
        }
        else if (normalizedType == VacationMovementType.Traspaso)
        {
            if (IsComponent(sourceRecordKey, VacationMovementSourceRecordKey.CierreConsolidacionTruncas))
            {
                // Solo las piernas expresamente marcadas por cierres V2 reclasifican truncas
                // como derecho legal. Los traspasos históricos siguen la regla genérica debajo.
                if (normalizedBag == VacationMovementBag.Truncas)
                    cell.Truncas += days;
                else if (normalizedBag == VacationMovementBag.Legales)
                    cell.Ganadas += days;

                cell.Saldo += days;
            }
            else
            {
                // Los traspasos históricos no crean derecho: mueven saldo sin alterar Ganadas
                // ni Truncas y se contabilizan aparte.
                cell.Traspasos += days;
                cell.Saldo += days;
            }
        }
    }

    /// <summary>
    /// Un histórico negativo sin enlace no es un reverso demostrado: queda en revisión, no acredita
    /// disponibilidad y conserva la evidencia original.
    /// </summary>
    public static bool RequiresReview(VacationLedgerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return IsHistoricalType(entry.Type)
            && entry.Days < 0m
            && entry.ReversalOfMovementId is null;
    }

    /// <summary>
    /// Equivalente para la entidad persistida, que todavía no expone el enlace de reverso: todo
    /// histórico negativo es ambiguo y queda en revisión.
    /// </summary>
    public static bool RequiresReview(VacationMovement movement)
    {
        ArgumentNullException.ThrowIfNull(movement);
        return IsHistoricalType(movement.Type) && movement.Days < 0m;
    }

    private static bool IsHistoricalType(string type) =>
        type is VacationMovementType.Ganadas
            or VacationMovementType.Tomadas
            or VacationMovementType.Compensadas
            or VacationMovementType.Vencidas;

    /// <summary>
    /// Normaliza el asiento original. Si es una contrapartida enlazada, el importe contable es el
    /// inverso exacto del original ya normalizado (evita que un reverso histórico se normalice dos
    /// veces y reste el doble).
    /// </summary>
    private static decimal NormalizeEntryDays(
        VacationLedgerEntry entry,
        IReadOnlyDictionary<int, VacationLedgerEntry> byId)
    {
        if (entry.ReversalOfMovementId is { } originalId
            && originalId != entry.Id
            && byId.TryGetValue(originalId, out var original))
        {
            // Una contrapartida de un histórico ambiguo no puede acreditar por sí sola.
            if (RequiresReview(original)) return 0m;

            return -NormalizeLegacySign(original.Type, original.Bag, original.Days);
        }

        return NormalizeLegacySign(entry.Type, entry.Bag, entry.Days);
    }

    private static decimal NormalizeLegacySign(string type, string? bag, decimal days) => type switch
    {
        // Los históricos positivos se normalizan por su naturaleza contable. Un histórico negativo
        // sin enlace nunca llega aquí porque queda en revisión.
        VacationMovementType.Ganadas => Math.Abs(days),
        VacationMovementType.Tomadas => -Math.Abs(days),
        VacationMovementType.Compensadas => -Math.Abs(days),
        VacationMovementType.Vencidas when string.Equals(bag, VacationMovementBag.Legales, StringComparison.OrdinalIgnoreCase)
            => -Math.Abs(days),
        _ => days,
    };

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
        target.Adelantadas += source.Adelantadas;
        target.Compensadas += source.Compensadas;
        target.Vencidas += source.Vencidas;
        target.VencidasRecibidas += source.VencidasRecibidas;
        target.Truncas += source.Truncas;
        target.Acumuladas += source.Acumuladas;
        target.AcumuladasConvenio += source.AcumuladasConvenio;
        target.EvidenceAcumuladas += source.EvidenceAcumuladas;
        target.Traspasos += source.Traspasos;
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
                Round(cell.Acumuladas + cell.AcumuladasConvenio + cell.EvidenceAcumuladas),
                Round(ganadas - cell.Tomadas - cell.Compensadas + cell.Acumuladas + cell.Traspasos));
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
                Round(cell.Acumuladas + cell.AcumuladasConvenio + cell.EvidenceAcumuladas),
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
            Round(cell.Acumuladas + cell.AcumuladasConvenio),
            Round(legalesGanadas - cell.Tomadas - cell.Compensadas - cell.Vencidas + cell.Truncas + cell.Traspasos));
    }

    /// <summary>
    /// La evidencia de apertura manda sobre la bolsa genérica del asiento. Solo se reemplazan
    /// bolsas de la familia legal; Truncas/Adelantadas conservan su significado.
    /// </summary>
    private static string? UseClassification(string? classificationBag, string? movementBag)
    {
        if (string.IsNullOrWhiteSpace(classificationBag)) return movementBag;
        if (string.IsNullOrWhiteSpace(movementBag)) return classificationBag;

        return IsLegalFamily(movementBag) ? classificationBag : movementBag;
    }

    private static bool IsLegalFamily(string bag) =>
        string.Equals(bag, VacationMovementBag.Legales, StringComparison.OrdinalIgnoreCase)
        || string.Equals(bag, VacationMovementBag.LegalesVencidas, StringComparison.OrdinalIgnoreCase)
        || string.Equals(bag, VacationMovementBag.LegalesVencidasAcumuladas, StringComparison.OrdinalIgnoreCase)
        || string.Equals(bag, VacationMovementBag.Acumuladas, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeBag(string bag)
    {
        var trimmed = bag.Trim();
        return trimmed == VacationMovementBag.Adelantada
            ? VacationMovementBag.Adelantadas
            : trimmed;
    }

    private static bool IsOpening(string? referenceType) =>
        string.Equals(referenceType, VacationMovementReference.Apertura, StringComparison.OrdinalIgnoreCase);

    private static bool IsComponent(string? sourceRecordKey, string component) =>
        string.Equals(sourceRecordKey, component, StringComparison.OrdinalIgnoreCase);

    private static bool IsActive(string state) =>
        string.Equals(state, VacationMovementState.Vigente, StringComparison.OrdinalIgnoreCase);

    private static decimal Round(decimal value) =>
        decimal.Round(value, 4, MidpointRounding.AwayFromZero);

    private static bool Eq(decimal left, decimal right) =>
        Math.Abs(left - right) <= Tolerance;

    private readonly record struct MovementView(
        int Id,
        string Type,
        string? Bag,
        string? Period,
        decimal Days,
        bool EsAcumulada,
        bool IsOpening,
        bool IsActive,
        string? SourceRecordKey,
        string? ReferenceType,
        string? ClassificationBag,
        decimal AccumulatedEvidence);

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
        public decimal AcumuladasConvenio { get; set; }
        public decimal EvidenceAcumuladas { get; set; }
        public decimal Traspasos { get; set; }
        public decimal Saldo { get; set; }
    }
}
