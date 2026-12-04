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
                && classification.TryGetValue((movement.EmployeeId, movement.Period), out var evidence))
            {
                entry = entry with { ClassificationBag = ResolveBag(evidence, asOf) };

                if (IsLegalBag(movement.Bag)
                    && evidence.AccumulatedDays > 0m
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
                    || !classification.TryGetValue((movement.EmployeeId, period), out var evidence)
                    || !IsLegalBag(allocation.Bag))
                {
                    return allocation;
                }

                return allocation with { Bag = ResolveBag(evidence, asOf) };
            })
            .ToList();
    }

    private static Dictionary<(int EmployeeId, string Period), VacationLedgerFinal> BuildClassification(
        IReadOnlyList<VacationLedgerFinal> ledger,
        DateOnly asOf) =>
        ledger
            .Where(row => IsLegalBag(row.BagType))
            .GroupBy(row => (row.EmployeeId, row.Period))
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderByDescending(row => !string.Equals(
                        ResolveBag(row, asOf),
                        VacationLedgerCategory.Legales,
                        StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(row => row.CalculatedAt)
                    .First());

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
    private static string ResolveBag(VacationLedgerFinal evidence, DateOnly asOf) =>
        string.Equals(evidence.BagType, VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase)
        && evidence.MaxUseDate is { } maxUse
        && maxUse < asOf
            ? VacationLedgerCategory.LegalesVencidas
            : evidence.BagType;
}
