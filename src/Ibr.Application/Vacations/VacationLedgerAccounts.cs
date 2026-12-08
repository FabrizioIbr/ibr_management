using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

public sealed record VacationLedgerFifoAllocation(
    string Period,
    string BagType,
    decimal Days);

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
        var reviewEntries = active
            .Where(VacationLedgerProjector.RequiresReview)
            .ToList();
        var nonReview = active
            .Where(entry => !VacationLedgerProjector.RequiresReview(entry))
            .ToList();
        var suspenseEntries = nonReview.Where(IsSuspenseCompensation).ToList();
        var accountEntries = nonReview.Where(entry => !IsSuspenseCompensation(entry)).ToList();

        var uniqueReservations = BuildUniqueReservations(reservations, out var conflicts);
        var totalReservations = uniqueReservations.Values.Sum(day => day.Days);

        var rows = new List<VacationLedgerAccountRow>();
        var operationalProjection = new List<VacationLedgerProjectionRow>();

        // Se agrupa por empleado Y vínculo: dos empleados sin vínculo no se agregan entre sí.
        foreach (var group in accountEntries.GroupBy(entry => new
                 {
                     entry.EmployeeId,
                     Vinculo = entry.VinculoLaboralId?.Trim() ?? string.Empty,
                 }))
        {
            var operative = !string.IsNullOrWhiteSpace(group.Key.Vinculo);
            var projection = VacationLedgerProjector.Build(group, allocations);

            if (operative)
                operationalProjection.AddRange(projection);

            foreach (var row in projection)
            {
                rows.Add(new VacationLedgerAccountRow(
                    group.Key.EmployeeId,
                    operative ? group.Key.Vinculo : null,
                    row.Period,
                    row.BagType,
                    row.Ganadas,
                    row.Truncas,
                    row.Tomadas,
                    row.Compensadas,
                    row.Vencidas,
                    row.Saldo,
                    ReservasAprobadas: 0m,
                    SaldoDisponible: operative ? Math.Max(0m, row.Saldo) : 0m,
                    SaldoEnSuspense: 0m,
                    row.Acumuladas)
                {
                    EsOperativa = operative,
                });
            }
        }

        var unassignedByVinculo = new Dictionary<(int EmployeeId, string Vinculo), decimal>();

        foreach (var reservation in uniqueReservations.Values)
        {
            if (string.IsNullOrWhiteSpace(reservation.VinculoLaboralId))
                continue;

            var vinculo = reservation.VinculoLaboralId.Trim();
            var employeeId = ResolveEmployeeId(rows, vinculo, reservation.EmployeeId);
            var remaining = reservation.Days;

            if (reservation.HasPeriod)
            {
                var index = FindDirectRow(rows, reservation, employeeId, vinculo);
                if (index >= 0)
                    remaining = ApplyToRow(rows, index, remaining);
            }
            else if (reservation.CanFifoByBag)
            {
                remaining = ApplyFifoByBag(rows, reservation, employeeId, vinculo, remaining);
            }

            if (remaining > 0m)
            {
                var key = (employeeId, vinculo);
                unassignedByVinculo[key] = unassignedByVinculo.GetValueOrDefault(key) + remaining;
            }
        }

        foreach (var group in suspenseEntries.GroupBy(entry => new
                 {
                     entry.EmployeeId,
                     Vinculo = entry.VinculoLaboralId?.Trim() ?? string.Empty,
                 }))
        {
            var operative = !string.IsNullOrWhiteSpace(group.Key.Vinculo);
            var suspense = group.Sum(entry => -entry.Days);

            rows.Add(new VacationLedgerAccountRow(
                group.Key.EmployeeId,
                operative ? group.Key.Vinculo : null,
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
                SaldoEnSuspense: suspense)
            {
                EsOperativa = operative,
            });
        }

        var suspenseByVinculo = rows
            .Where(row => row.EsOperativa && row.BagType == "Suspense")
            .GroupBy(row => (row.EmployeeId, Vinculo: row.VinculoLaboralId ?? string.Empty))
            .ToDictionary(group => group.Key, group => group.Sum(row => row.SaldoEnSuspense));
        var holdKeys = unassignedByVinculo.Keys.Union(suspenseByVinculo.Keys).ToList();
        var holds = holdKeys
            .Select(key => new VacationVinculoHold(
                key.EmployeeId,
                key.Vinculo,
                unassignedByVinculo.GetValueOrDefault(key),
                suspenseByVinculo.GetValueOrDefault(key)))
            .ToList();
        var unassignedOperationalReservations = unassignedByVinculo.Values.Sum();

        var totalPending = rows.Sum(row => row.SaldoPendiente);
        var totalSuspense = rows.Sum(row => row.SaldoEnSuspense);
        var totalNoOperativo = rows
            .Where(row => !row.EsOperativa)
            .Sum(row => row.SaldoPendiente + row.SaldoEnSuspense);
        var operationalSuspense = rows
            .Where(row => row.EsOperativa)
            .Sum(row => row.SaldoEnSuspense);
        var operationalRowsAvailable = rows
            .Where(row => row.EsOperativa)
            .Sum(row => row.SaldoDisponible);

        // El planificador solo puede consumir sobre filas operativas. Las reservas sin período se
        // asignan por FIFO cuando hay bolsa; si no hay evidencia, quedan como retención global y
        // las compensaciones en suspense nunca se FIFOean.
        var totalAvailable = operationalRowsAvailable
            - unassignedOperationalReservations
            - operationalSuspense;

        return new VacationLedgerAccountSummary(
            rows
                .OrderBy(row => row.EmployeeId)
                .ThenBy(row => row.Period)
                .ThenBy(row => row.BagType)
                .ThenBy(row => row.VinculoLaboralId)
                .ToList(),
            totalPending,
            totalReservations,
            totalSuspense,
            totalAvailable,
            conflicts)
        {
            BagBalance = VacationBagFifo.FromProjection(operationalProjection),
            TotalNoOperativo = totalNoOperativo,
            ReservasSinAsignar = unassignedOperationalReservations,
            Holds = holds,
            ReviewEntries = reviewEntries,
        };
    }

    /// <summary>
    /// Asignación FIFO V2 de un goce sin período acreditado. Ordena por bolsa
    /// (vencida/acumulada/disponible/adelantada) y, dentro de la bolsa, por período más antiguo.
    /// Devuelve exactamente lo consumido; lo que excede el saldo no se imputa.
    /// </summary>
    public static IReadOnlyList<VacationLedgerFifoAllocation> AllocateFifo(
        IReadOnlyList<VacationLedgerAccountRow> rows,
        int employeeId,
        string vinculoLaboralId,
        decimal days)
    {
        var working = rows.ToList();
        return AllocateFifoInPlace(working, employeeId, vinculoLaboralId, days);
    }

    /// <summary>Igual que <see cref="AllocateFifo"/> pero descuenta las filas mutables del llamador.</summary>
    public static IReadOnlyList<VacationLedgerFifoAllocation> AllocateFifoInPlace(
        IList<VacationLedgerAccountRow> rows,
        int employeeId,
        string vinculoLaboralId,
        decimal days)
    {
        var remaining = Math.Max(0m, days);
        var result = new List<VacationLedgerFifoAllocation>();
        if (remaining <= 0m) return result;

        var candidates = Enumerable.Range(0, rows.Count)
            .Where(index => rows[index].EsOperativa
                && rows[index].EmployeeId == employeeId
                && SameText(rows[index].VinculoLaboralId, vinculoLaboralId)
                && rows[index].BagType != "Suspense")
            .OrderBy(index => AllocationPriority(rows[index]))
            .ThenBy(index => rows[index].Period, StringComparer.Ordinal)
            .ToList();

        foreach (var index in candidates)
        {
            if (remaining <= 0m) break;
            var before = rows[index].SaldoDisponible;
            remaining = ApplyToRow(rows, index, remaining);
            var taken = before - rows[index].SaldoDisponible;
            if (taken <= 0m) continue;

            result.Add(new VacationLedgerFifoAllocation(
                rows[index].Period,
                rows[index].BagType,
                taken));
        }

        return result;
    }

    private static int AllocationPriority(VacationLedgerAccountRow row) => row.BagType switch
    {
        VacationLedgerCategory.LegalesVencidas
            when row.DiasAcumulados > 0m && row.DiasAcumulados >= row.SaldoPendiente => 1,
        VacationLedgerCategory.LegalesVencidas => 0,
        VacationLedgerCategory.LegalesAcumuladas => 1,
        VacationLedgerCategory.Legales when row.DerechosGenerados > 0m => 2,
        VacationLedgerCategory.Legales => 3,
        _ => 4,
    };

    private static bool IsSuspenseCompensation(VacationLedgerEntry entry) =>
        (entry.Type == VacationMovementType.Compensacion
         || entry.Type == VacationMovementType.Compensadas)
        && string.IsNullOrWhiteSpace(entry.Period);

    private static Dictionary<(int EmployeeId, string Vinculo, DateOnly Date), VacationReservationDay>
        BuildUniqueReservations(
            IEnumerable<VacationReservationDay>? reservations,
            out IReadOnlyList<VacationReservationConflict> conflicts)
    {
        var grouped = new Dictionary<(int EmployeeId, string Vinculo, DateOnly Date), List<VacationReservationDay>>();

        foreach (var reservation in reservations ?? [])
        {
            if (reservation.Days <= 0m) continue;

            var key = (
                reservation.EmployeeId,
                reservation.VinculoLaboralId ?? string.Empty,
                reservation.Date);

            if (!grouped.TryGetValue(key, out var list))
            {
                list = [];
                grouped[key] = list;
            }

            list.Add(reservation);
        }

        var unique = new Dictionary<(int EmployeeId, string Vinculo, DateOnly Date), VacationReservationDay>();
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

    private static int FindDirectRow(
        IReadOnlyList<VacationLedgerAccountRow> rows,
        VacationReservationDay reservation,
        int employeeId,
        string vinculo)
    {
        var candidates = Enumerable.Range(0, rows.Count)
            .Where(index => rows[index].EsOperativa
                && rows[index].EmployeeId == employeeId
                && SameText(rows[index].VinculoLaboralId, vinculo)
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

    private static decimal ApplyFifoByBag(
        List<VacationLedgerAccountRow> rows,
        VacationReservationDay reservation,
        int employeeId,
        string vinculo,
        decimal remaining)
    {
        var bag = reservation.Bag!;

        // Mismo orden que VacationBagPool: vencida → acumulada → disponible; dentro de la bolsa,
        // período más antiguo primero. Solo se usan filas del mismo empleado y vínculo.
        var candidates = Enumerable.Range(0, rows.Count)
            .Where(index => rows[index].EsOperativa
                && rows[index].EmployeeId == employeeId
                && SameText(rows[index].VinculoLaboralId, vinculo)
                && BagMatches(bag, rows[index].BagType))
            .OrderBy(index => BagPriority(rows[index].BagType))
            .ThenBy(index => rows[index].Period, StringComparer.Ordinal)
            .ToList();

        foreach (var index in candidates)
        {
            if (remaining <= 0m) break;
            remaining = ApplyToRow(rows, index, remaining);
        }

        return remaining;
    }

    private static decimal ApplyToRow(
        IList<VacationLedgerAccountRow> rows,
        int index,
        decimal days)
    {
        var row = rows[index];
        var available = Math.Max(0m, row.SaldoPendiente - row.ReservasAprobadas);
        var take = Math.Min(available, days);
        if (take <= 0m) return days;

        var reserved = row.ReservasAprobadas + take;
        rows[index] = row with
        {
            ReservasAprobadas = reserved,
            SaldoDisponible = Math.Max(0m, row.SaldoPendiente - reserved),
        };

        return days - take;
    }

    private static int ResolveEmployeeId(
        IReadOnlyList<VacationLedgerAccountRow> rows,
        string vinculo,
        int declared)
    {
        if (declared != 0) return declared;

        var row = rows.FirstOrDefault(item =>
            item.EsOperativa && SameText(item.VinculoLaboralId, vinculo));
        if (row is not null) return row.EmployeeId;

        // Clave canónica BUK:{EmployeeID}:{FechaIngreso}.
        if (vinculo.StartsWith("BUK:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = vinculo.Split(':');
            if (parts.Length >= 2 && int.TryParse(parts[1], out var employeeId))
                return employeeId;
        }

        return 0;
    }

    private static bool SameText(string? left, string? right) =>
        string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    /// <summary>Disponibilidad operativa del vínculo tras sus reservas sin asignar y suspense.</summary>
    public static decimal DisponibleVinculo(
        VacationLedgerAccountSummary summary,
        int employeeId,
        string vinculoLaboralId)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var rows = summary.Rows
            .Where(row => row.EsOperativa
                && row.EmployeeId == employeeId
                && SameText(row.VinculoLaboralId, vinculoLaboralId)
                && row.BagType != "Suspense")
            .ToList();

        var hold = summary.Holds.FirstOrDefault(item =>
            item.EmployeeId == employeeId && SameText(item.VinculoLaboralId, vinculoLaboralId));

        return rows.Sum(row => row.SaldoDisponible)
               - (hold?.ReservasSinAsignar ?? 0m)
               - (hold?.Suspense ?? 0m);
    }

    /// <summary>Disponibilidad operativa de un período dentro del vínculo.</summary>
    public static decimal DisponiblePeriodo(
        VacationLedgerAccountSummary summary,
        int employeeId,
        string vinculoLaboralId,
        string period)
    {
        ArgumentNullException.ThrowIfNull(summary);

        return summary.Rows
            .Where(row => row.EsOperativa
                && row.EmployeeId == employeeId
                && SameText(row.VinculoLaboralId, vinculoLaboralId)
                && string.Equals(row.Period, period, StringComparison.OrdinalIgnoreCase)
                && row.BagType != "Suspense")
            .Sum(row => row.SaldoDisponible);
    }

    /// <summary>
    /// Disponibilidad operativa de una bolsa concreta dentro del período. Reutiliza la proyección y
    /// las reservas ya asignadas; no usa saldo de otro vínculo ni de otro periodo.
    /// </summary>
    public static decimal DisponiblePorBolsa(
        VacationLedgerAccountSummary summary,
        int employeeId,
        string vinculoLaboralId,
        string period,
        string bag)
    {
        ArgumentNullException.ThrowIfNull(summary);

        return summary.Rows
            .Where(row => row.EsOperativa
                && row.EmployeeId == employeeId
                && SameText(row.VinculoLaboralId, vinculoLaboralId)
                && string.Equals(row.Period, period, StringComparison.OrdinalIgnoreCase)
                && BagMatches(bag, row.BagType))
            .Sum(row => row.SaldoDisponible);
    }

    private static int BagPriority(string bagType) => bagType switch
    {
        VacationLedgerCategory.LegalesVencidas => 0,
        VacationLedgerCategory.LegalesAcumuladas => 1,
        VacationLedgerCategory.Legales => 2,
        _ => 3,
    };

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
/// Reglas de reverso: una sola contrapartida, signo opuesto, misma magnitud, empleado, vínculo,
/// período de devengo, período de imputación y bolsa. No se admiten reversos parciales.
/// </summary>
public static class VacationLedgerReversals
{
    private const decimal Tolerance = 0.01m;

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

            if (VacationLedgerProjector.RequiresReview(original))
            {
                errors.Add($"La contrapartida {reversal.Id} revierte un histórico negativo sin enlace; requiere revisión.");
                continue;
            }

            if (original.EmployeeId != reversal.EmployeeId)
            {
                errors.Add($"La contrapartida {reversal.Id} no pertenece al mismo empleado que el original {original.Id}.");
                continue;
            }

            if (!Same(original.VinculoLaboralId, reversal.VinculoLaboralId))
            {
                errors.Add($"La contrapartida {reversal.Id} debe conservar el vínculo del original {original.Id}.");
                continue;
            }

            if (!Same(original.EarningPeriodId, reversal.EarningPeriodId))
            {
                errors.Add($"La contrapartida {reversal.Id} debe conservar el período de devengo del original {original.Id}.");
                continue;
            }

            if (!Same(original.Period, reversal.Period))
            {
                errors.Add($"La contrapartida {reversal.Id} debe conservar el período de imputación del original {original.Id}.");
                continue;
            }

            if (!Same(original.Bag, reversal.Bag))
            {
                errors.Add($"La contrapartida {reversal.Id} debe conservar la bolsa del original {original.Id}.");
                continue;
            }

            if (!string.Equals(original.Type, reversal.Type, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"La contrapartida {reversal.Id} debe conservar el tipo del original {original.Id}.");
                continue;
            }

            if (Math.Sign(original.Days) == Math.Sign(reversal.Days) || reversal.Days == 0m)
            {
                errors.Add($"La contrapartida {reversal.Id} debe tener signo opuesto al original {original.Id}.");
                continue;
            }

            if (Math.Abs(Math.Abs(original.Days) - Math.Abs(reversal.Days)) > Tolerance)
            {
                errors.Add($"La contrapartida {reversal.Id} debe tener la misma magnitud absoluta que el original {original.Id}; no se admiten reversos parciales.");
            }
        }

        return errors;
    }

    private static bool Same(string? left, string? right) =>
        string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.OrdinalIgnoreCase);
}
