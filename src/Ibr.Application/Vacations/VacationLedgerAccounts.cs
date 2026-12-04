using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

/// <summary>
/// Contabilidad pura sobre el Ledger. Separa saldo pendiente, reservas, disponible y suspense, y
/// reutiliza <see cref="VacationLedgerProjector"/> y <see cref="VacationBagFifo"/> para no crear
/// una segunda regla de proyección ni un segundo FIFO.
/// </summary>
public static class VacationLedgerAccounts
{
    public static VacationLedgerAccountSummary Build(
        IEnumerable<VacationLedgerEntry> entries,
        IEnumerable<VacationMovementAllocation>? allocations = null,
        IEnumerable<VacationReservationDay>? reservations = null)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var all = entries.ToList();
        var reversalErrors = VacationLedgerReversals.Validate(all);
        if (reversalErrors.Count > 0)
            throw new InvalidOperationException(string.Join(" ", reversalErrors));

        var active = all.Where(entry => entry.IsActive).ToList();
        var suspenseEntries = active.Where(IsSuspenseCompensation).ToList();
        var accountEntries = active.Where(entry => !IsSuspenseCompensation(entry)).ToList();

        var uniqueReservations = BuildUniqueReservations(reservations, out var conflicts);
        var totalReservations = uniqueReservations.Values.Sum(day => day.Days);
        var assignedReservations = uniqueReservations.Values.Where(day => day.IsAssigned).ToList();

        var rows = new List<VacationLedgerAccountRow>();
        var projectionRows = new List<VacationLedgerProjectionRow>();

        foreach (var group in accountEntries.GroupBy(entry => entry.VinculoLaboralId ?? string.Empty))
        {
            var vinculo = group.Key;
            var projection = VacationLedgerProjector.Build(group, allocations);
            projectionRows.AddRange(projection);

            foreach (var row in projection)
            {
                rows.Add(new VacationLedgerAccountRow(
                    string.IsNullOrWhiteSpace(vinculo) ? null : vinculo,
                    row.Period,
                    row.BagType,
                    row.Ganadas,
                    row.Truncas,
                    row.Tomadas,
                    row.Compensadas,
                    row.Vencidas,
                    row.Saldo,
                    ReservasAprobadas: 0m,
                    SaldoDisponible: row.Saldo,
                    SaldoEnSuspense: 0m));
            }
        }

        foreach (var reservation in assignedReservations)
        {
            var index = FindRow(rows, reservation);
            if (index < 0) continue;

            var row = rows[index];
            var reserved = row.ReservasAprobadas + reservation.Days;
            rows[index] = row with
            {
                ReservasAprobadas = reserved,
                SaldoDisponible = row.SaldoPendiente - reserved,
            };
        }

        foreach (var group in suspenseEntries.GroupBy(entry => entry.VinculoLaboralId ?? string.Empty))
        {
            var vinculo = group.Key;
            var suspense = group.Sum(entry => -entry.Days);
            rows.Add(new VacationLedgerAccountRow(
                string.IsNullOrWhiteSpace(vinculo) ? null : vinculo,
                Period: string.Empty,
                BagType: "Suspense",
                DerechosGenerados: 0m,
                TruncasGeneradas: 0m,
                GoceEfectivo: 0m,
                Compensaciones: 0m,
                VencimientosTraspasos: 0m,
                SaldoPendiente: 0m,
                ReservasAprobadas: 0m,
                SaldoDisponible: 0m,
                SaldoEnSuspense: suspense));
        }

        var totalPending = rows.Sum(row => row.SaldoPendiente);
        var totalSuspense = rows.Sum(row => row.SaldoEnSuspense);
        // El global resta cada reserva única y cada compensación en suspense exactamente una vez.
        var totalAvailable = totalPending - totalReservations - totalSuspense;

        return new VacationLedgerAccountSummary(
            rows
                .OrderBy(row => row.Period)
                .ThenBy(row => row.BagType)
                .ThenBy(row => row.VinculoLaboralId)
                .ToList(),
            totalPending,
            totalReservations,
            totalSuspense,
            totalAvailable,
            conflicts)
        {
            BagBalance = VacationBagFifo.FromProjection(projectionRows),
        };
    }

    private static bool IsSuspenseCompensation(VacationLedgerEntry entry) =>
        (entry.Type == VacationMovementType.Compensacion
         || entry.Type == VacationMovementType.Compensadas)
        && string.IsNullOrWhiteSpace(entry.Period);

    private static Dictionary<(string Vinculo, DateOnly Date), VacationReservationDay> BuildUniqueReservations(
        IEnumerable<VacationReservationDay>? reservations,
        out IReadOnlyList<VacationReservationConflict> conflicts)
    {
        var grouped = new Dictionary<(string Vinculo, DateOnly Date), List<VacationReservationDay>>();

        foreach (var reservation in reservations ?? [])
        {
            if (reservation.Days <= 0m) continue;

            var key = (reservation.VinculoLaboralId ?? string.Empty, reservation.Date);
            if (!grouped.TryGetValue(key, out var list))
            {
                list = [];
                grouped[key] = list;
            }

            list.Add(reservation);
        }

        var unique = new Dictionary<(string Vinculo, DateOnly Date), VacationReservationDay>();
        var foundConflicts = new List<VacationReservationConflict>();

        foreach (var (key, list) in grouped)
        {
            var ids = list.Select(item => item.VacationId).Distinct().OrderBy(id => id).ToList();
            if (ids.Count > 1)
                foundConflicts.Add(new VacationReservationConflict(key.Date, ids));

            // El mismo día descuenta una sola vez; se conserva el mayor valor y todos los IDs.
            unique[key] = list
                .OrderByDescending(item => item.Days)
                .ThenBy(item => item.VacationId)
                .First();
        }

        conflicts = foundConflicts
            .OrderBy(conflict => conflict.Date)
            .ToList();

        return unique;
    }

    private static int FindRow(IReadOnlyList<VacationLedgerAccountRow> rows, VacationReservationDay reservation)
    {
        var vinculo = reservation.VinculoLaboralId ?? string.Empty;
        var candidates = Enumerable.Range(0, rows.Count)
            .Where(index => string.Equals(rows[index].VinculoLaboralId ?? string.Empty, vinculo, StringComparison.OrdinalIgnoreCase)
                && string.Equals(rows[index].Period, reservation.Period, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(reservation.Bag)
                    || BagMatches(reservation.Bag, rows[index].BagType)))
            .ToList();

        if (candidates.Count == 0) return -1;

        if (string.IsNullOrWhiteSpace(reservation.Bag))
        {
            foreach (var index in candidates)
            {
                if (rows[index].BagType == VacationLedgerCategory.Legales)
                    return index;
            }
        }

        return candidates[0];
    }

    private static bool BagMatches(string bag, string bagType)
    {
        var normalized = bag.Trim();
        if (normalized == VacationMovementBag.Adelantada)
            normalized = VacationMovementBag.Adelantadas;

        return normalized switch
        {
            VacationMovementBag.Legales => bagType == VacationLedgerCategory.Legales,
            VacationMovementBag.Truncas => bagType == VacationLedgerCategory.Legales,
            VacationMovementBag.Adelantadas => bagType == VacationLedgerCategory.Legales,
            VacationMovementBag.LegalesVencidas => bagType == VacationLedgerCategory.LegalesVencidas,
            VacationMovementBag.LegalesVencidasAcumuladas => bagType == VacationLedgerCategory.LegalesVencidas,
            VacationMovementBag.Acumuladas => bagType == VacationLedgerCategory.LegalesAcumuladas,
            _ => string.Equals(normalized, bagType, StringComparison.OrdinalIgnoreCase),
        };
    }
}

/// <summary>
/// Reglas de reverso: una sola contrapartida por asiento original, signo opuesto y original
/// contabilizado. Un original excluido con contrapartida vigente devolvería dos veces; se rechaza.
/// </summary>
public static class VacationLedgerReversals
{
    public static IReadOnlyList<string> Validate(IEnumerable<VacationLedgerEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var list = entries.ToList();
        var byId = list.Where(entry => entry.Id != 0).ToDictionary(entry => entry.Id);
        var errors = new List<string>();

        foreach (var group in list
                     .Where(entry => entry.ReversalOfMovementId is not null)
                     .GroupBy(entry => entry.ReversalOfMovementId!.Value))
        {
            if (group.Count() > 1)
            {
                errors.Add($"El asiento {group.Key} tiene más de una contrapartida.");
                continue;
            }

            var reversal = group.Single();
            if (!byId.TryGetValue(group.Key, out var original))
            {
                errors.Add($"La contrapartida {reversal.Id} apunta a un asiento original inexistente ({group.Key}).");
                continue;
            }

            if (!original.IsActive)
            {
                errors.Add($"El asiento original {original.Id} está excluido y además tiene contrapartida vigente.");
                continue;
            }

            if (original.EmployeeId != reversal.EmployeeId)
            {
                errors.Add($"La contrapartida {reversal.Id} no pertenece al mismo empleado que el original {original.Id}.");
                continue;
            }

            if (Math.Sign(original.Days) == Math.Sign(reversal.Days) || reversal.Days == 0m)
            {
                errors.Add($"La contrapartida {reversal.Id} debe tener signo opuesto al original {original.Id}.");
                continue;
            }

            if (!string.Equals(original.Type, reversal.Type, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"La contrapartida {reversal.Id} debe conservar el tipo del original {original.Id}.");
                continue;
            }

            if (!string.IsNullOrWhiteSpace(original.Bag)
                && !string.IsNullOrWhiteSpace(reversal.Bag)
                && !string.Equals(original.Bag, reversal.Bag, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"La contrapartida {reversal.Id} debe conservar la bolsa del original {original.Id}.");
            }
        }

        return errors;
    }
}
