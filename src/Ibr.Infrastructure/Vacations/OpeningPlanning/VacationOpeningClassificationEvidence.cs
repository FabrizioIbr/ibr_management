using Ibr.Application.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Recupera la clasificación de bolsa que la apertura dejó en C4 pero que los movimientos
/// publicados conservaron como <c>Legales</c>. No crea derechos ni mueve saldos: solo adjunta
/// la evidencia de vencida/acumulada y su porción AC-VN a los asientos de la corrida.
/// </summary>
internal static class VacationOpeningClassificationEvidence
{
    public static IReadOnlyList<VacationLedgerEntry> EnrichEntries(
        IReadOnlyList<VacationMovement> movements,
        IReadOnlyList<VacationLedgerFinal> ledger,
        DateOnly asOf)
    {
        var classification = BuildClassification(ledger, asOf);
        var accumulatedAttached = new HashSet<(int EmployeeId, string Period)>();
        var explicitAccumulated = movements
            .Where(movement => movement.EsAcumulada
                               && movement.State == VacationMovementState.Vigente
                               && !string.IsNullOrWhiteSpace(movement.Period))
            .Select(movement => (movement.EmployeeId, movement.Period!))
            .ToHashSet();
        var entries = new List<VacationLedgerEntry>(movements.Count);

        foreach (var movement in movements.OrderBy(movement => movement.Id))
        {
            var entry = VacationLedgerEntry.FromMovement(
                movement,
                movement.VinculoLaboralId,
                movement.EarningPeriodId,
                movement.ReversalOfMovementId,
                movement.PostingKey);

            if (IsOpening(movement)
                && !string.IsNullOrWhiteSpace(movement.Period)
                && classification.TryGetValue((movement.EmployeeId, movement.Period), out var candidates)
                && Pick(candidates, movement.Bag, asOf) is { } evidence)
            {
                entry = entry with { ClassificationBag = ResolveBag(evidence, asOf) };

                if (IsLegalBag(movement.Bag)
                    && evidence.AccumulatedDays > 0m
                    && !explicitAccumulated.Contains((movement.EmployeeId, movement.Period))
                    && accumulatedAttached.Add((movement.EmployeeId, movement.Period)))
                {
                    entry = entry with { AccumulatedEvidence = evidence.AccumulatedDays };
                }
            }

            entries.Add(entry);
        }

        return entries;
    }

    public static IReadOnlyList<VacationMovementAllocation> EnrichAllocations(
        IReadOnlyList<VacationMovementAllocation> allocations,
        IReadOnlyList<VacationMovement> movements,
        IReadOnlyList<VacationLedgerFinal> ledger,
        DateOnly asOf)
    {
        var classification = BuildClassification(ledger, asOf);
        var openingMovements = movements
            .Where(IsOpening)
            .ToDictionary(movement => movement.Id);

        return allocations
            .Select(allocation =>
            {
                if (!openingMovements.TryGetValue(allocation.MovementId, out var movement)) return allocation;

                var period = !string.IsNullOrWhiteSpace(allocation.Period)
                    ? allocation.Period
                    : movement.Period ?? movement.EarningPeriodId;
                if (string.IsNullOrWhiteSpace(period)
                    || !classification.TryGetValue((movement.EmployeeId, period), out var candidates)
                    || !IsLegalBag(allocation.Bag)
                    || Pick(candidates, allocation.Bag, asOf) is not { } evidence)
                {
                    return allocation;
                }

                return allocation with { Bag = ResolveBag(evidence, asOf) };
            })
            .ToList();
    }

    private static Dictionary<(int EmployeeId, string Period), List<VacationLedgerFinal>> BuildClassification(
        IReadOnlyList<VacationLedgerFinal> ledger,
        DateOnly asOf) =>
        ledger
            .Where(row => IsLegalBag(row.BagType))
            .GroupBy(row => (row.EmployeeId, row.Period))
            .ToDictionary(group => group.Key, group => group.ToList());

    private static VacationLedgerFinal? Pick(
        IReadOnlyList<VacationLedgerFinal> candidates,
        string? movementBag,
        DateOnly asOf)
    {
        if (candidates.Count == 0) return null;
        var withData = candidates.Where(row => !VacationLedgerProjector.IsEmpty(row)).ToList();
        if (withData.Count > 0) candidates = withData;

        var wantsExpired = string.Equals(movementBag, VacationMovementBag.LegalesVencidas, StringComparison.OrdinalIgnoreCase)
            || string.Equals(movementBag, VacationMovementBag.LegalesVencidasAcumuladas, StringComparison.OrdinalIgnoreCase)
            || string.Equals(movementBag, VacationMovementBag.Acumuladas, StringComparison.OrdinalIgnoreCase);

        var ordered = candidates
            .OrderByDescending(row => row.CalculatedAt)
            .ThenByDescending(row => row.IsCurrent)
            .ToList();

        if (wantsExpired)
        {
            return ordered.FirstOrDefault(row =>
                       !string.Equals(ResolveBag(row, asOf), VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase))
                   ?? ordered[0];
        }

        return ordered.FirstOrDefault(row =>
                   string.Equals(ResolveBag(row, asOf), VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase))
               ?? ordered.FirstOrDefault(row =>
                   !string.Equals(ResolveBag(row, asOf), VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase))
               ?? ordered[0];
    }

    private static bool IsOpening(VacationMovement movement) =>
        string.Equals(movement.ReferenceType, VacationMovementReference.Apertura, StringComparison.OrdinalIgnoreCase)
        || (movement.OpeningRunId is not null
            && movement.SourceRecordKey?.StartsWith("Opening:", StringComparison.Ordinal) == true);

    private static bool IsLegalBag(string? bag) =>
        string.IsNullOrWhiteSpace(bag)
        || string.Equals(bag, VacationMovementBag.Legales, StringComparison.OrdinalIgnoreCase)
        || string.Equals(bag, VacationMovementBag.LegalesVencidas, StringComparison.OrdinalIgnoreCase)
        || string.Equals(bag, VacationMovementBag.LegalesVencidasAcumuladas, StringComparison.OrdinalIgnoreCase)
        || string.Equals(bag, VacationMovementBag.Acumuladas, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// C4 es la evidencia de la clasificación original. Un período abierto como Legales que ya
    /// superó su máximo goce se proyecta como vencido sin tocar su saldo.
    /// </summary>
    internal static string ResolveBag(VacationLedgerFinal evidence, DateOnly asOf) =>
        string.Equals(evidence.BagType, VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase)
        && evidence.MaxUseDate is { } maxUse
        && maxUse < asOf
            ? VacationLedgerCategory.LegalesVencidas
            : evidence.BagType;
}
