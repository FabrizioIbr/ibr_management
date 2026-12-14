using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Lector oficial V2. El libro de movimientos es la autoridad; las reservas se calculan con la
/// misma regla del motor y el Ledger Final solo aporta fechas/truncas de compatibilidad.
/// Reutiliza <see cref="VacationLedgerAccounts"/> y <see cref="VacationLedgerProjector"/>.
/// </summary>
public sealed class OfficialV2PlanningLedgerReader(TimeProvider clock) : IPlanningLedgerReader
{
    public async Task<PlanningLedgerSnapshot> LoadAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        CancellationToken cancellationToken = default) =>
        await LoadAsync(db, employeeIds, asOf, preloadedRequests: null, cancellationToken);

    public async Task<PlanningLedgerSnapshot> LoadAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        IReadOnlyList<VacationRequest>? preloadedRequests,
        CancellationToken cancellationToken = default)
    {
        if (employeeIds.Count == 0) return PlanningLedgerSnapshot.Empty;

        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        var movements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);
        var neutralizedMovementIds = FindExactlyReversedMovementIds(movements);
        if (neutralizedMovementIds.Count > 0)
            movements = movements.Where(movement => !neutralizedMovementIds.Contains(movement.Id)).ToList();
        var effectiveAssignments = await VacationEffectiveAssignments
            .LoadAsync(db, ids, cancellationToken);
        var assignments = effectiveAssignments.ToAllocations();
        var assignmentsByMovement = effectiveAssignments
            .GroupBy(row => row.MovementId)
            .ToDictionary(group => group.Key, group => group.ToList());

        // Solo la versión vigente es evidencia operativa. Las versiones desactivadas quedan
        // como histórico/rollback y no se recuperan silenciosamente en la lectura de saldos.
        var ledger = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId) && row.IsCurrent)
            .ToListAsync(cancellationToken);
        var ledgerByEmployee = ledger.GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationLedgerFinal>)group.ToList());

        var enrichedEntries = VacationOpeningClassificationEvidence.EnrichEntries(movements, ledger, asOf);
        var enrichedAssignments = VacationOpeningClassificationEvidence.EnrichAllocations(
            assignments, movements, ledger, asOf);

        var reservations = await VacationReservationBuilder.BuildAsync(
            db, ids, asOf, cancellationToken: cancellationToken, preloadedRequests: preloadedRequests);
        var blockedEmployees = movements
            .Where(movement => movement.ReviewState == VacationOpeningReviewPolicy.ReviewState)
            .Select(movement => movement.EmployeeId)
            .Concat(ledger
                .Where(row => row.Confidence == VacationOpeningReviewPolicy.LowConfidence
                              && !VacationLedgerProjector.IsEmpty(row))
                .Select(row => row.EmployeeId))
            .ToHashSet();
        // La proyección vigente se identifica por empleado/período/bolsa. Si hay más de una
        // identidad laboral para esa misma clave, el esquema no puede representarlas sin
        // colisión; nunca elegir una silenciosamente para una escritura oficial.
        foreach (var duplicate in ledger
                     .GroupBy(row => (row.EmployeeId, row.Period, row.BagType))
                     .Where(group => group.Select(row => IdentityKey(row))
                         .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
            blockedEmployees.Add(duplicate.Key.EmployeeId);
        var ledgerByKey = ledger
            .GroupBy(row => (row.EmployeeId, row.Period, row.BagType))
            .ToDictionary(group => group.Key, group => group.OrderByDescending(row => row.CalculatedAt).First());
        var ledgerByPeriod = ledger
            .GroupBy(row => (row.EmployeeId, row.Period))
            .ToDictionary(group => group.Key, group => group.OrderByDescending(row => row.CalculatedAt).First());

        var employeeEntities = await db.Employees
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.EmployeeId))
            .ToListAsync(cancellationToken);
        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => ids.Contains(period.EmployeeId))
            .ToListAsync(cancellationToken);
        var peruCutoffStartUtc = asOf.ToDateTime(TimeOnly.MinValue).AddHours(5);
        var peruCutoffEndUtc = asOf.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(5);
        var untrackedBukEvidence = await db.VacationConsolidationEvidences.AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId) && row.TrackingId == null
                && row.QueriedAt >= peruCutoffStartUtc.AddDays(-30)
                && row.QueriedAt < peruCutoffEndUtc)
            .OrderByDescending(row => row.QueriedAt)
            .ToListAsync(cancellationToken);
        var latestUntrackedEvidence = untrackedBukEvidence
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => group.First());
        var periodsByEmployee = employeePeriods.ToLookup(period => period.EmployeeId);
        var linksByEmployee = new Dictionary<int, IReadOnlyList<VacationLaborLink>>();
        foreach (var employee in employeeEntities)
        {
            try
            {
                linksByEmployee[employee.EmployeeId] = VacationLaborLinkResolver.Resolve(
                    employee,
                    periodsByEmployee[employee.EmployeeId]);
            }
            catch (InvalidOperationException)
            {
                linksByEmployee[employee.EmployeeId] = [];
                blockedEmployees.Add(employee.EmployeeId);
            }
        }

        // Los asientos legacy sin dimensiones se asocian a un vínculo solo cuando la etiqueta
        // del período corresponde a exactamente un vínculo local. Con reingresos ambiguos no se
        // elige ninguno. El período del asiento es el respaldo del EarningPeriodId ausente.
        var projectionEntries = enrichedEntries.Select(entry =>
        {
            if (IsSuspenseCompensation(entry)) return entry;
            var entryLink = entry.VinculoLaboralId?.Trim();
            var entryPeriod = entry.Period?.Trim();
            var entryEarningPeriod = entry.EarningPeriodId?.Trim();
            if (!string.IsNullOrWhiteSpace(entryLink) && !string.IsNullOrWhiteSpace(entryEarningPeriod))
                return entry;
            if (string.IsNullOrWhiteSpace(entryPeriod))
            {
                // Los movimientos de goce pueden distribuirse entre varios períodos. En ese
                // caso la identidad temporal autoritativa está en las asignaciones efectivas,
                // no en las columnas agregadas del movimiento.
                if (string.Equals(entry.Type, VacationMovementType.Goce, StringComparison.Ordinal)
                    && assignmentsByMovement.TryGetValue(entry.Id, out var movementAssignments)
                    && movementAssignments.Count > 0
                    && movementAssignments.All(row => row.IdentidadCompleta)
                    && movementAssignments.Select(row => row.VinculoLaboralId!.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
                {
                    var assignedLink = movementAssignments[0].VinculoLaboralId!.Trim();
                    if (string.IsNullOrWhiteSpace(entryLink) || SameText(entryLink, assignedLink))
                        return entry with { VinculoLaboralId = entryLink ?? assignedLink };
                }

                blockedEmployees.Add(entry.EmployeeId);
                return entry;
            }

            var links = linksByEmployee.GetValueOrDefault(entry.EmployeeId) ?? [];
            var matchingLinks = links.Where(link =>
                ResolvePeriod(link.HireDate, entryPeriod, asOf) is { } period
                && (link.TerminationDate is null || period.Start <= link.TerminationDate.Value))
                .ToList();
            var resolvedLink = !string.IsNullOrWhiteSpace(entryLink)
                ? matchingLinks.FirstOrDefault(link => SameText(link.VinculoLaboralId, entryLink))
                : matchingLinks.Count == 1 ? matchingLinks[0] : null;
            if (resolvedLink is null)
            {
                blockedEmployees.Add(entry.EmployeeId);
                return entry;
            }

            return entry with
            {
                VinculoLaboralId = entryLink ?? resolvedLink.VinculoLaboralId,
                EarningPeriodId = entryEarningPeriod ?? entryPeriod,
            };
        }).ToList();
        var summary = VacationLedgerAccounts.Build(projectionEntries, enrichedAssignments, reservations);

        var calculatedAt = clock.GetUtcNow().UtcDateTime;
        var rows = new List<VacationLedgerFinal>();
        var summaryLookup = summary.Rows
            .Where(row => !string.Equals(row.BagType, "Suspense", StringComparison.OrdinalIgnoreCase))
            .GroupBy(row => (row.EmployeeId, Vinculo: row.VinculoLaboralId ?? string.Empty, row.Period, row.BagType))
            .ToDictionary(group => group.Key, group => group.First());

        foreach (var employeeGroup in projectionEntries.GroupBy(entry => entry.EmployeeId))
        {
            var employeeId = employeeGroup.Key;
            var links = linksByEmployee.GetValueOrDefault(employeeId) ?? [];
            var currentLink = VacationLaborLinkResolver.Current(links);
            var projectedForEmployee = new List<VacationLedgerFinal>();

            // Se proyecta por vínculo: dos contrataciones con la misma etiqueta anual no se suman.
            foreach (var linkGroup in employeeGroup.GroupBy(entry => entry.VinculoLaboralId?.Trim() ?? string.Empty))
            {
                var groupVinculo = string.IsNullOrWhiteSpace(linkGroup.Key) ? null : linkGroup.Key;
                var projection = VacationLedgerProjector.Build(
                    linkGroup.Where(entry => !IsSuspenseCompensation(entry)), enrichedAssignments);
                if (projection.Count == 0) continue;

                var link = groupVinculo is null
                    ? null
                    : links.FirstOrDefault(item => SameText(item.VinculoLaboralId, groupVinculo));
                var anchor = link?.HireDate;

                foreach (var row in projection)
                {
                    summaryLookup.TryGetValue(
                        (employeeId, groupVinculo ?? string.Empty, row.Period, row.BagType), out var summaryRow);
                    ledgerByKey.TryGetValue((employeeId, row.Period, row.BagType), out var ledgerRow);
                    if (ledgerRow is null)
                        ledgerByPeriod.TryGetValue((employeeId, row.Period), out ledgerRow);

                    // La identidad la fija el movimiento o la fila existente; nunca se inventa
                    // a partir del HireDate actual.
                    var vinculo = groupVinculo
                        ?? (string.IsNullOrWhiteSpace(ledgerRow?.VinculoLaboralId)
                            ? null
                            : ledgerRow!.VinculoLaboralId!.Trim())
                        ?? (string.IsNullOrWhiteSpace(summaryRow?.VinculoLaboralId)
                            ? null
                            : summaryRow!.VinculoLaboralId!.Trim());

                    // Las fechas se resuelven contra el ancla del vínculo identificado, no contra
                    // la contratación actual.
                    var laborPeriod = anchor is { } hireDate
                        ? ResolvePeriod(hireDate, row.Period, asOf)
                        : null;

                    // Se conservan las fechas del Ledger cuando pertenecen al período del vínculo
                    // identificado; si son de otra contratación (p. ej. reingreso con la misma
                    // etiqueta), se recalculan desde el ancla de ese vínculo.
                    var keepLedgerDates = ledgerRow?.PeriodStartDate is { } ledgerStart
                        && (laborPeriod is null
                            || (ledgerStart >= laborPeriod.Start && ledgerStart <= laborPeriod.End));

                    var periodEntries = linkGroup.Where(entry => entry.Period == row.Period).ToList();
                    if (periodEntries.Select(entry => entry.EarningPeriodId?.Trim() ?? string.Empty)
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                        blockedEmployees.Add(employeeId);
                    var hasTruncasEvidence = periodEntries.Any(VacationTruncasRecognition.IsRecognizedTrunca);
                    var truncas = row.Truncas != 0m || hasTruncasEvidence
                        ? row.Truncas
                        : ledgerRow?.TruncatedDays ?? 0m;
                    var reservas = summaryRow?.ReservasAprobadas ?? 0m;
                    var neto = summaryRow?.SaldoPendiente ?? row.Saldo;
                    var earningPeriodId = FirstNonEmpty(periodEntries.Select(entry => entry.EarningPeriodId))
                        ?? ledgerRow?.EarningPeriodId
                        ?? row.Period;

                    projectedForEmployee.Add(new VacationLedgerFinal
                    {
                        Id = ledgerRow?.Id ?? 0,
                        EmployeeId = employeeId,
                        Period = row.Period,
                        PeriodStartDate = keepLedgerDates ? ledgerRow!.PeriodStartDate : laborPeriod?.Start ?? ledgerRow?.PeriodStartDate,
                        PeriodEndDate = keepLedgerDates ? ledgerRow!.PeriodEndDate : laborPeriod?.End ?? ledgerRow?.PeriodEndDate,
                        MaxUseDate = keepLedgerDates ? ledgerRow!.MaxUseDate : laborPeriod?.End.AddYears(1) ?? ledgerRow?.MaxUseDate,
                        BagType = row.BagType,
                        EarnedDays = row.Ganadas,
                        TakenDays = row.Tomadas,
                        CompensatedDays = row.Compensadas,
                        AdvancedDays = row.Adelantadas,
                        ExpiredDays = row.Vencidas,
                        TruncatedDays = truncas,
                        AccumulatedDays = row.Acumuladas,
                        PendingBalance = neto,
                        IsCurrent = true,
                        VinculoLaboralId = vinculo,
                        EarningPeriodId = earningPeriodId,
                        OpeningRunId = ledgerRow?.OpeningRunId,
                        ReservasAprobadas = reservas,
                        SuspenseDays = 0m,
                        Confidence = ledgerRow?.Confidence,
                        CalculatedAt = calculatedAt,
                    });
                }
            }

            // El índice vigente solo admite una fila por empleado/período/tipo. Si dos vínculos
            // distintos producen la misma clave, se conserva el que ya identifica la fila vigente
            // (o el vínculo actual) y el otro se reporta como colisión; nunca se suman ni se
            // sobrescriben silenciosamente.
            foreach (var keyGroup in projectedForEmployee
                         .GroupBy(row => (row.Period, row.BagType))
                         .Where(group => group
                             .Select(row => row.VinculoLaboralId ?? string.Empty)
                             .Distinct(StringComparer.OrdinalIgnoreCase)
                             .Count() > 1))
            {
                ledgerByKey.TryGetValue((employeeId, keyGroup.Key.Period, keyGroup.Key.BagType), out var existing);
                var preferred = keyGroup.FirstOrDefault(row => SameText(row.VinculoLaboralId, existing?.VinculoLaboralId))
                    ?? keyGroup.FirstOrDefault(row => SameText(row.VinculoLaboralId, currentLink?.VinculoLaboralId))
                    ?? keyGroup.OrderBy(row => row.VinculoLaboralId ?? string.Empty, StringComparer.OrdinalIgnoreCase).First();

                foreach (var discarded in keyGroup.Where(row => !ReferenceEquals(row, preferred)))
                {
                    projectedForEmployee.Remove(discarded);
                }
                blockedEmployees.Add(employeeId);
            }

            rows.AddRange(projectedForEmployee);
        }

        var suspenseByEmployee = new Dictionary<int, decimal>();
        var noCurrentNeedEmployees = new HashSet<int>();
        foreach (var hold in summary.Holds.Where(hold => hold.Suspense > 0m))
        {
            suspenseByEmployee[hold.EmployeeId] = suspenseByEmployee.GetValueOrDefault(hold.EmployeeId) + hold.Suspense;
            rows.Add(new VacationLedgerFinal
            {
                Id = -hold.EmployeeId,
                EmployeeId = hold.EmployeeId,
                Period = string.Empty,
                BagType = VacationLedgerCategory.Legales,
                PendingBalance = -hold.Suspense,
                SuspenseDays = hold.Suspense,
                VinculoLaboralId = hold.VinculoLaboralId,
                IsCurrent = true,
                CalculatedAt = calculatedAt,
            });
        }
        // C4 sigue siendo evidencia oficial de la apertura. Un empleado sin movimientos V2 conserva
        // sus filas históricas (clasificación, fechas, acumuladas, truncas y confianza) en lugar de
        // convertirlas en saldo Buk. Solo se bloquea cuando no existe ninguna evidencia oficial V2 ni C4.
        var employeesWithMovements = projectionEntries.Select(entry => entry.EmployeeId).ToHashSet();
        foreach (var employeeId in ids.Where(id => !employeesWithMovements.Contains(id)))
        {
            var evidence = (ledgerByEmployee.GetValueOrDefault(employeeId) ?? [])
                .GroupBy(row => (row.Period, row.BagType))
                .Select(group => group
                    .OrderByDescending(row => row.CalculatedAt)
                    .First())
                .ToList();

            var evidenceLinks = linksByEmployee.GetValueOrDefault(employeeId) ?? [];
            if (evidenceLinks.Count > 1)
            {
                var currentVinculo = VacationLaborLinkResolver.Current(evidenceLinks)?.VinculoLaboralId;
                var currentOnly = evidence
                    .Where(row => SameText(row.VinculoLaboralId, currentVinculo))
                    .ToList();
                if (currentOnly.Count != evidence.Count
                    && evidence.Any(row => Math.Abs(row.PendingBalance) > 0.00005m))
                {
                    blockedEmployees.Add(employeeId);
                }

                evidence = currentOnly;
            }

            if (evidence.Count == 0)
            {
                var employee = employeeEntities.FirstOrDefault(row => row.EmployeeId == employeeId);
                var currentLink = VacationLaborLinkResolver.Current(evidenceLinks);
                var currentPeriod = currentLink is null ? null : VacationPeriodResolver.Resolve(asOf, currentLink.HireDate);
                latestUntrackedEvidence.TryGetValue(employeeId, out var bukObservation);
                var observedToday = bukObservation is not null
                    && bukObservation.QueriedAt >= peruCutoffStartUtc
                    && bukObservation.QueriedAt < peruCutoffEndUtc;
                var syncedZeroToday = employee is not null
                    && employee.SaldosBukSyncAt is { } syncedAt
                    && syncedAt >= peruCutoffStartUtc && syncedAt < peruCutoffEndUtc
                    && (employee.SaldoActualBuk ?? 0m) == 0m
                    && (employee.SaldoLegalesBuk ?? 0m) == 0m
                    && (employee.SaldoLegalesVencidasBuk ?? 0m) == 0m;
                var validEmptyObservation = string.Equals(employee?.Status, "activo", StringComparison.OrdinalIgnoreCase)
                    && currentLink is not null && currentPeriod is not null
                    && bukObservation is not null
                    && SameText(bukObservation.VinculoLaboralId, currentLink.VinculoLaboralId)
                    && SameText(bukObservation.EarningPeriodId, currentPeriod.Label)
                    && bukObservation.QueryResult == VacationConsolidationEvidenceResult.Empty
                    && bukObservation.IsComplete
                    && bukObservation.Evaluation == VacationConsolidationEvidenceEvaluation.NoEvidence
                    && bukObservation.NormalizedEvidenceJson is null
                    && (observedToday || (currentPeriod.IsFirst && syncedZeroToday))
                    && !reservations.Any(row => row.EmployeeId == employeeId)
                    && !summary.Holds.Any(row => row.EmployeeId == employeeId);
                if (validEmptyObservation)
                    noCurrentNeedEmployees.Add(employeeId);
                else
                    blockedEmployees.Add(employeeId);
                continue;
            }

            if (evidence.Any(row =>
                    !VacationLedgerProjector.IsEmpty(row)
                    && string.Equals(row.Confidence, VacationOpeningReviewPolicy.LowConfidence, StringComparison.OrdinalIgnoreCase)))
            {
                blockedEmployees.Add(employeeId);
            }

            foreach (var row in evidence)
            {
                row.IsCurrent = true;
                rows.Add(row);
            }
        }

        return new PlanningLedgerSnapshot(rows, suspenseByEmployee)
        {
            BlockedEmployees = blockedEmployees,
            NoCurrentNeedEmployees = noCurrentNeedEmployees,
            Holds = summary.Holds,
        };
    }

    private static string? FirstNonEmpty(IEnumerable<string?> values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    private static bool SameText(string? left, string? right) =>
        string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    private static string IdentityKey(VacationLedgerFinal row) =>
        $"{row.VinculoLaboralId?.Trim() ?? string.Empty}\u001f{row.EarningPeriodId?.Trim() ?? string.Empty}";

    private static HashSet<int> FindExactlyReversedMovementIds(IReadOnlyList<VacationMovement> movements)
    {
        var byId = movements.ToDictionary(movement => movement.Id);
        var neutralized = new HashSet<int>();
        foreach (var reversal in movements.Where(movement => movement.ReversalOfMovementId is not null))
        {
            if (!byId.TryGetValue(reversal.ReversalOfMovementId!.Value, out var original)
                || reversal.EmployeeId != original.EmployeeId
                || reversal.Days != -original.Days
                || !SameValue(reversal.Type, original.Type)
                || !SameValue(reversal.Bag, original.Bag)
                || !SameValue(reversal.Period, original.Period)
                || !SameValue(reversal.EarningPeriodId, original.EarningPeriodId)
                || !SameValue(reversal.VinculoLaboralId, original.VinculoLaboralId)
                || reversal.EsAcumulada != original.EsAcumulada)
                continue;

            // Las contrapartidas con identidad completa ya se proyectan normalmente y pueden
            // ser necesarias para reconciliar snapshots históricos. Solo retiramos del lector
            // el par neutro que, por dimensión incompleta, produciría un bloqueo aunque su neto
            // contable sea exactamente cero.
            if (!string.IsNullOrWhiteSpace(original.Period)) continue;

            neutralized.Add(original.Id);
            neutralized.Add(reversal.Id);
        }
        return neutralized;
    }

    private static bool SameValue(string? left, string? right) =>
        string.Equals(left?.Trim() ?? string.Empty, right?.Trim() ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);

    private static bool IsSuspenseCompensation(VacationLedgerEntry entry) =>
        (entry.Type == VacationMovementType.Compensacion || entry.Type == VacationMovementType.Compensadas)
        && string.IsNullOrWhiteSpace(entry.Period);

    private static VacationLaborPeriod? ResolvePeriod(DateOnly? hireDate, string period, DateOnly asOf)
    {
        if (hireDate is not { } hire || string.IsNullOrWhiteSpace(period)) return null;
        return VacationPeriodResolver
            .Generate(hire, asOf, extraFuture: 2)
            .FirstOrDefault(candidate => string.Equals(candidate.Label, period, StringComparison.OrdinalIgnoreCase));
    }
}
