using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

public sealed record VacationRegularizationRightTarget(
    string Period,
    decimal EarnedDays,
    string VinculoLaboralId,
    string EarningPeriodId,
    bool HasDefinitiveEvidence,
    bool IdentityUnambiguous,
    int? ClosureId = null,
    decimal CompensatedDays = 0m,
    string? BukEvidenceKey = null,
    DateOnly? PeriodStart = null,
    DateOnly? PeriodEnd = null);

public sealed record VacationRegularizationAssignmentTarget(
    string Bag,
    string Period,
    decimal Days);

public sealed record VacationRegularizationRequestTarget(
    int VacationId,
    int MovementId,
    decimal CalendarDays,
    string VinculoLaboralId,
    string EarningPeriodId,
    bool HasDefinitiveEvidence,
    bool IdentityUnambiguous,
    IReadOnlyList<VacationRegularizationAssignmentTarget> Assignments);

public sealed record VacationRegularizationAggregateConsumptionTarget(
    int VacationId,
    decimal RequestCalendarDays,
    string Period,
    decimal CurrentDays,
    decimal TargetDays,
    decimal VerifiedRequestDays,
    decimal OtherIdentifiedDays,
    string VinculoLaboralId,
    string EarningPeriodId,
    bool HasDefinitiveEvidence,
    bool IdentityUnambiguous);

public sealed record VacationRegularizationMovementProposal(
    string Kind,
    int? ReversesMovementId,
    string Period,
    decimal Days,
    string PostingKey,
    int? ClosureId = null);

public sealed record VacationRegularizationClosureProposal(
    int ClosureId,
    string Period,
    decimal EarnedDays,
    decimal ClosingBalance);

public sealed record VacationLedgerRegularizationSimulationResult(
    string Status,
    string SimulationKey,
    IReadOnlyList<VacationLedgerProjectionRow> Before,
    IReadOnlyList<VacationLedgerProjectionRow> After,
    IReadOnlyList<VacationRegularizationMovementProposal> MovementProposals,
    IReadOnlyList<VacationRegularizationClosureProposal> ClosureProposals,
    IReadOnlyList<string> ReviewReasons)
{
    public IReadOnlyDictionary<string, decimal> RecognizedRightsBefore { get; init; } =
        new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, decimal> RecognizedRightsAfter { get; init; } =
        new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Simula regularizaciones focalizadas sobre un snapshot inmutable. Usa el proyector Ledger V2
/// para ambas vistas y solo devuelve propuestas; no accede a persistencia ni modifica los asientos.
/// El llamador debe proporcionar asignaciones efectivas (por ejemplo, desde
/// <see cref="VacationEffectiveAssignments.LoadAsync"/>) y evidencia de identidad ya conciliada.
/// </summary>
public static class VacationLedgerRegularizationSimulation
{
    private const decimal Tolerance = 0.00005m;

    public static VacationLedgerRegularizationSimulationResult Simulate(
        int employeeId,
        IReadOnlyList<VacationLedgerEntry> movements,
        IReadOnlyList<VacationMovementAllocation> effectiveAssignments,
        IReadOnlyList<VacationRegularizationRightTarget> rightTargets,
        IReadOnlyList<VacationRegularizationRequestTarget> requestTargets,
        IReadOnlyList<VacationRegularizationAggregateConsumptionTarget>? aggregateTargets = null)
    {
        ArgumentNullException.ThrowIfNull(movements);
        ArgumentNullException.ThrowIfNull(effectiveAssignments);
        ArgumentNullException.ThrowIfNull(rightTargets);
        ArgumentNullException.ThrowIfNull(requestTargets);
        aggregateTargets ??= [];
        if (employeeId <= 0) throw new ArgumentOutOfRangeException(nameof(employeeId));

        var reasons = new List<string>();
        if (movements.Any(item => item.EmployeeId != employeeId))
            reasons.Add("El snapshot contiene movimientos de m�s de un colaborador.");

        foreach (var target in rightTargets)
        {
            if (target.EarnedDays < 0m)
                reasons.Add($"{target.Period}: el derecho objetivo no puede ser negativo.");
            if (!target.HasDefinitiveEvidence)
                reasons.Add($"{target.Period}: falta evidencia definitiva del derecho.");
            if (!target.IdentityUnambiguous || string.IsNullOrWhiteSpace(target.VinculoLaboralId)
                || string.IsNullOrWhiteSpace(target.EarningPeriodId))
                reasons.Add($"{target.Period}: identidad laboral o per�odo de devengo ambiguo.");
            if (rightTargets.Count(item => Same(item.Period, target.Period)) > 1)
                reasons.Add($"{target.Period}: hay m�s de un objetivo de derecho para el mismo per�odo.");

            var periodIdentity = movements.Where(item => Same(item.Period, target.Period)
                    && item.Bag is VacationMovementBag.Legales or VacationMovementBag.LegalesVencidas
                    && item.IsActive
                    && !string.IsNullOrWhiteSpace(item.VinculoLaboralId))
                .Select(item => (item.VinculoLaboralId!.Trim(), item.EarningPeriodId?.Trim() ?? string.Empty))
                .Distinct()
                .ToList();
            if (periodIdentity.Count > 1
                || (periodIdentity.Count == 1
                    && (!Same(periodIdentity[0].Item1, target.VinculoLaboralId)
                        || !Same(periodIdentity[0].Item2, target.EarningPeriodId))))
                reasons.Add($"{target.Period}: los movimientos actuales no corresponden inequ�vocamente a la identidad objetivo.");
            var expiredOpeningRights = movements.Where(item => item.IsActive
                && (Same(item.Period, target.Period) || Same(item.EarningPeriodId, target.Period))
                && item.Bag == VacationMovementBag.LegalesVencidas
                && item.Type == VacationMovementType.Ajuste
                && item.SourceRecordKey is VacationOpeningComponent.Derechos or "Regularizacion:Derecho"
                && !VacationRightRecognition.IsExactlyReversed(item, movements))
                .ToList();
            if (expiredOpeningRights.Any(item => string.IsNullOrWhiteSpace(item.VinculoLaboralId)
                    || string.IsNullOrWhiteSpace(item.EarningPeriodId)
                    || !Same(item.VinculoLaboralId, target.VinculoLaboralId)
                    || !Same(item.EarningPeriodId, target.EarningPeriodId)))
                reasons.Add($"{target.Period}: el derecho de apertura vencido carece de v�nculo o per�odo de devengo coincidente.");
            if (movements.Any(item => Same(item.Period, target.Period)
                                      && item.ReferenceType == VacationMovementReference.Apertura
                                      && item.SourceRecordKey == VacationOpeningComponent.Derechos
                                      && !target.HasDefinitiveEvidence))
                reasons.Add($"{target.Period}: el derecho proviene de una apertura hist�rica; requiere revisi�n individual y no se regulariza con este flujo focalizado.");
        }

        foreach (var target in requestTargets)
        {
            if (!target.HasDefinitiveEvidence)
                reasons.Add($"Solicitud {target.VacationId}: falta evidencia definitiva de asignaci�n.");
            if (!target.IdentityUnambiguous || string.IsNullOrWhiteSpace(target.VinculoLaboralId)
                || string.IsNullOrWhiteSpace(target.EarningPeriodId))
                reasons.Add($"Solicitud {target.VacationId}: identidad laboral o de devengo ambigua.");
            if (Math.Abs(target.Assignments.Sum(item => item.Days) - target.CalendarDays) > Tolerance)
                reasons.Add($"Solicitud {target.VacationId}: las asignaciones objetivo no suman sus d�as calendario.");
            if (target.Assignments.Any(item => item.Days <= 0m
                                               || string.IsNullOrWhiteSpace(item.Period)
                                               || string.IsNullOrWhiteSpace(item.Bag)))
                reasons.Add($"Solicitud {target.VacationId}: hay asignaciones objetivo inv�lidas.");
            if (target.Assignments.GroupBy(item => (item.Bag.Trim(), item.Period.Trim()),
                    new AssignmentKeyComparer()).Any(group => group.Count() > 1))
                reasons.Add($"Solicitud {target.VacationId}: hay asignaciones objetivo duplicadas por bolsa y per�odo.");

            var source = movements.Where(item => item.Id == target.MovementId
                && item.Type == VacationMovementType.Goce
                && item.ReferenceType == VacationMovementReference.Solicitud
                && item.ReferenceId == target.VacationId
                && item.IsActive
                && item.ReversalOfMovementId is null).ToList();
            if (source.Count != 1)
            {
                reasons.Add($"Solicitud {target.VacationId}: no se identifica un �nico movimiento Goce vigente.");
                continue;
            }

            var sourceMovement = source[0];
            if (!Same(sourceMovement.VinculoLaboralId, target.VinculoLaboralId)
                || (!string.IsNullOrWhiteSpace(sourceMovement.EarningPeriodId)
                    && !Same(sourceMovement.EarningPeriodId, target.EarningPeriodId)))
                reasons.Add($"Solicitud {target.VacationId}: el movimiento no coincide con la identidad objetivo.");
            if (Math.Abs(Math.Abs(sourceMovement.Days) - target.CalendarDays) > Tolerance)
                reasons.Add($"Solicitud {target.VacationId}: el movimiento no coincide con los d�as calendario.");

            var existing = effectiveAssignments.Where(item => item.MovementId == target.MovementId).ToList();
            if (Math.Abs(existing.Sum(item => item.Days) - target.CalendarDays) > Tolerance)
                reasons.Add($"Solicitud {target.VacationId}: las asignaciones efectivas actuales est�n incompletas o ambiguas.");
            if (existing.Any(item => string.IsNullOrWhiteSpace(item.Period) || string.IsNullOrWhiteSpace(item.Bag)))
                reasons.Add($"Solicitud {target.VacationId}: una asignaci�n efectiva no tiene bolsa o per�odo.");
        }

        foreach (var target in aggregateTargets)
        {
            if (!target.HasDefinitiveEvidence)
                reasons.Add($"{target.Period}: falta evidencia definitiva del consumo agregado.");
            if (!target.IdentityUnambiguous || string.IsNullOrWhiteSpace(target.VinculoLaboralId)
                || string.IsNullOrWhiteSpace(target.EarningPeriodId))
                reasons.Add($"{target.Period}: identidad del consumo agregado ambigua.");
            if (target.CurrentDays < 0m || target.TargetDays < 0m
                || target.VerifiedRequestDays < 0m || target.OtherIdentifiedDays < 0m)
                reasons.Add($"{target.Period}: los d�as del consumo agregado no pueden ser negativos.");
            if (Math.Abs(target.TargetDays - target.VerifiedRequestDays - target.OtherIdentifiedDays) > Tolerance)
                reasons.Add($"{target.Period}: el consumo objetivo agregado no concilia con la evidencia.");

            var sourceDays = movements.Where(item => item.IsActive
                    && Same(item.Period, target.Period)
                    && item.ReferenceType == VacationMovementReference.Apertura
                    && item.SourceRecordKey == VacationOpeningComponent.GoceMacro
                    && Same(item.VinculoLaboralId, target.VinculoLaboralId))
                .Sum(item => -item.Days);
            if (Math.Abs(sourceDays - target.CurrentDays) > Tolerance)
                reasons.Add($"{target.Period}: Opening:GoceMacro suma {Decimal(sourceDays)} y el objetivo informa {Decimal(target.CurrentDays)}.");
        }

        foreach (var evidenceGroup in aggregateTargets.GroupBy(item => (item.VacationId, item.RequestCalendarDays)))
        {
            if (Math.Abs(evidenceGroup.Sum(item => item.VerifiedRequestDays) - evidenceGroup.Key.RequestCalendarDays) > Tolerance)
                reasons.Add($"Solicitud {evidenceGroup.Key.VacationId}: la evidencia asignada no suma sus d�as calendario.");
        }

        var before = VacationLedgerProjector.Build(movements, effectiveAssignments);
        var recognizedRightsBefore = RecognizedRights(rightTargets, before, movements);
        var simulationKey = BuildSimulationKey(employeeId, movements, effectiveAssignments, rightTargets, requestTargets, aggregateTargets);
        if (reasons.Count > 0)
        {
            return new VacationLedgerRegularizationSimulationResult(
                "PendienteRevision", simulationKey, before, before, [], [], reasons.Distinct().ToList())
            {
                RecognizedRightsBefore = recognizedRightsBefore,
                RecognizedRightsAfter = recognizedRightsBefore,
            };
        }

        var afterMovements = movements.ToList();
        var afterAssignments = effectiveAssignments.ToList();
        var movementProposals = new List<VacationRegularizationMovementProposal>();
        var closureProposals = new List<VacationRegularizationClosureProposal>();
        var closureTargets = new List<VacationRegularizationRightTarget>();
        var nextSyntheticId = Math.Min(-1, movements.Where(item => item.Id < 0).Select(item => item.Id).DefaultIfEmpty(0).Min() - 1);

        foreach (var target in rightTargets)
        {
            var current = VacationRightRecognition.SumRecognizedEarned(target.Period,
                target.VinculoLaboralId, target.EarningPeriodId, before, movements,
                target.PeriodStart, target.PeriodEnd);
            var delta = decimal.Round(target.EarnedDays - current, 4, MidpointRounding.AwayFromZero);
            if (delta != 0m)
            {
                var key = $"RegularizeRight:{simulationKey}:{target.Period}";
                afterMovements.Add(new VacationLedgerEntry(
                    nextSyntheticId--, employeeId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                    target.Period, DateOnly.MinValue, delta,
                    VinculoLaboralId: target.VinculoLaboralId,
                    EarningPeriodId: target.EarningPeriodId,
                    PostingKey: key,
                    ReferenceType: target.ClosureId is null ? "Regularizacion" : VacationMovementReference.Cierre,
                    ReferenceId: target.ClosureId,
                    SourceRecordKey: "Regularizacion:Derecho"));
                movementProposals.Add(new VacationRegularizationMovementProposal(
                    "AjusteDerecho", null, target.Period, delta, key, target.ClosureId));
            }

            if (target.ClosureId is not null) closureTargets.Add(target);
        }

        foreach (var target in aggregateTargets)
        {
            var delta = decimal.Round(target.TargetDays - target.CurrentDays, 4, MidpointRounding.AwayFromZero);
            if (delta == 0m) continue;

            var key = $"RegularizeAggregate:{simulationKey}:{target.VacationId}:{target.Period}";
            afterMovements.Add(new VacationLedgerEntry(
                nextSyntheticId--, employeeId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                target.Period, DateOnly.MinValue, -delta,
                VinculoLaboralId: target.VinculoLaboralId,
                EarningPeriodId: target.EarningPeriodId,
                PostingKey: key,
                ReferenceType: VacationMovementReference.Apertura,
                SourceRecordKey: VacationOpeningComponent.GoceMacro));
            movementProposals.Add(new VacationRegularizationMovementProposal(
                "AjusteConsumoAgregado", null, target.Period, -delta, key));
        }

        foreach (var target in requestTargets)
        {
            var original = movements.Single(item => item.Id == target.MovementId);
            var current = effectiveAssignments.Where(item => item.MovementId == target.MovementId)
                .OrderBy(item => item.Bag, StringComparer.Ordinal)
                .ThenBy(item => item.Period, StringComparer.Ordinal)
                .ToList();
            var desired = target.Assignments
                .OrderBy(item => item.Bag, StringComparer.Ordinal)
                .ThenBy(item => item.Period, StringComparer.Ordinal)
                .ToList();
            if (current.Count == desired.Count && current.Zip(desired).All(pair =>
                    Same(pair.First.Bag, pair.Second.Bag)
                    && Same(pair.First.Period, pair.Second.Period)
                    && pair.First.Days == pair.Second.Days))
                continue;

            var reversalId = nextSyntheticId--;
            var replacementId = nextSyntheticId--;
            var reversalKey = $"RegularizeGoce:{simulationKey}:{target.VacationId}:reverse";
            var replacementKey = $"RegularizeGoce:{simulationKey}:{target.VacationId}:replace";
            afterMovements.Add(original with
            {
                Id = reversalId,
                Days = -original.Days,
                ReversalOfMovementId = original.Id,
                PostingKey = reversalKey,
                SourceRecordKey = "Regularizacion:ReversoGoce",
            });
            afterMovements.Add(original with
            {
                Id = replacementId,
                Bag = desired.Count == 1 ? desired[0].Bag : null,
                Period = desired.Count == 1 ? desired[0].Period : null,
                Days = -target.CalendarDays,
                ReversalOfMovementId = null,
                PostingKey = replacementKey,
                SourceRecordKey = "Regularizacion:GoceReasignado",
            });

            afterAssignments.RemoveAll(item => item.MovementId == target.MovementId);
            afterAssignments.AddRange(desired.Select(item => new VacationMovementAllocation(
                replacementId, item.Bag, item.Period, item.Days)));
            movementProposals.Add(new VacationRegularizationMovementProposal(
                "ReversoGoce", original.Id, original.Period ?? string.Empty, -original.Days, reversalKey));
            movementProposals.Add(new VacationRegularizationMovementProposal(
                "GoceReasignado", original.Id, desired.Count == 1 ? desired[0].Period : string.Empty,
                -target.CalendarDays, replacementKey));
        }

        var after = VacationLedgerProjector.Build(afterMovements, afterAssignments);
        var recognizedRightsAfter = RecognizedRights(rightTargets, after, afterMovements);
        foreach (var target in closureTargets)
        {
            var projected = after.FirstOrDefault(row => Same(row.Period, target.Period)
                && row.BagType == VacationLedgerCategory.Legales);
            var taken = projected?.Tomadas ?? 0m;
            var compensated = projected?.Compensadas ?? target.CompensatedDays;
            closureProposals.Add(new VacationRegularizationClosureProposal(
                target.ClosureId!.Value,
                target.Period,
                target.EarnedDays,
                decimal.Round(target.EarnedDays - taken - compensated, 4, MidpointRounding.AwayFromZero)));
        }
        var hasChanges = movementProposals.Count > 0;
        var hasNewDeficit = after.Any(row => row.Saldo < -Tolerance
            && (before.FirstOrDefault(old => Same(old.Period, row.Period) && old.BagType == row.BagType)?.Saldo
                ?? 0m) >= -Tolerance);
        if (hasNewDeficit)
        {
            return new VacationLedgerRegularizationSimulationResult(
                "PendienteRevision", simulationKey, before, after, movementProposals, closureProposals,
                ["La proyecci�n corregida genera un saldo negativo nuevo; requiere evidencia o revisi�n adicional."])
            {
                RecognizedRightsBefore = recognizedRightsBefore,
                RecognizedRightsAfter = recognizedRightsAfter,
            };
        }

        return new VacationLedgerRegularizationSimulationResult(
            hasChanges ? "Regularizable" : "Correcto",
            simulationKey,
            before,
            after,
            movementProposals,
            closureProposals,
            [])
        {
            RecognizedRightsBefore = recognizedRightsBefore,
            RecognizedRightsAfter = recognizedRightsAfter,
        };
    }

    private static IReadOnlyDictionary<string, decimal> RecognizedRights(
        IReadOnlyList<VacationRegularizationRightTarget> targets,
        IReadOnlyList<VacationLedgerProjectionRow> projection,
        IReadOnlyList<VacationLedgerEntry> movements) =>
        targets.GroupBy(target => target.Period, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key,
                group => VacationRightRecognition.SumRecognizedEarned(group.Key,
                    group.First().VinculoLaboralId, group.First().EarningPeriodId, projection, movements,
                    group.First().PeriodStart, group.First().PeriodEnd),
                StringComparer.OrdinalIgnoreCase);

    private static string BuildSimulationKey(
        int employeeId,
        IReadOnlyList<VacationLedgerEntry> movements,
        IReadOnlyList<VacationMovementAllocation> effectiveAssignments,
        IReadOnlyList<VacationRegularizationRightTarget> rights,
        IReadOnlyList<VacationRegularizationRequestTarget> requests,
        IReadOnlyList<VacationRegularizationAggregateConsumptionTarget> aggregateTargets)
    {
        var canonical = new StringBuilder($"{employeeId}\n");
        foreach (var movement in movements.OrderBy(item => item.Id))
            canonical.Append($"M|{movement.Id}|{movement.Type}|{movement.Bag}|{movement.Period}|{Decimal(movement.Days)}|{movement.State}|{movement.ReferenceType}|{movement.ReferenceId}|{movement.SourceRecordKey}|{movement.VinculoLaboralId}|{movement.EarningPeriodId}|{movement.ReversalOfMovementId}|{movement.PostingKey}\n");
        foreach (var assignment in effectiveAssignments.OrderBy(item => item.MovementId)
                     .ThenBy(item => item.Bag, StringComparer.Ordinal)
                     .ThenBy(item => item.Period, StringComparer.Ordinal))
            canonical.Append($"E|{assignment.MovementId}|{assignment.Bag}|{assignment.Period}|{Decimal(assignment.Days)}\n");
        foreach (var item in rights.OrderBy(item => item.Period, StringComparer.Ordinal))
            canonical.Append($"R|{item.Period}|{Decimal(item.EarnedDays)}|{item.VinculoLaboralId}|{item.EarningPeriodId}|{item.ClosureId}|{item.BukEvidenceKey}\n");
        foreach (var request in requests.OrderBy(item => item.VacationId))
        {
            canonical.Append($"Q|{request.VacationId}|{request.MovementId}|{Decimal(request.CalendarDays)}|{request.VinculoLaboralId}|{request.EarningPeriodId}\n");
            foreach (var item in request.Assignments.OrderBy(item => item.Bag, StringComparer.Ordinal)
                         .ThenBy(item => item.Period, StringComparer.Ordinal))
                canonical.Append($"A|{item.Bag}|{item.Period}|{Decimal(item.Days)}\n");
        }
        foreach (var item in aggregateTargets.OrderBy(item => item.VacationId).ThenBy(item => item.Period, StringComparer.Ordinal))
            canonical.Append($"G|{item.VacationId}|{Decimal(item.RequestCalendarDays)}|{item.Period}|{Decimal(item.CurrentDays)}|{Decimal(item.TargetDays)}|{Decimal(item.VerifiedRequestDays)}|{Decimal(item.OtherIdentifiedDays)}|{item.VinculoLaboralId}|{item.EarningPeriodId}\n");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }

    private static string Decimal(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static bool Same(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

    private sealed class AssignmentKeyComparer : IEqualityComparer<(string, string)>
    {
        public bool Equals((string, string) left, (string, string) right) =>
            Same(left.Item1, right.Item1) && Same(left.Item2, right.Item2);

        public int GetHashCode((string, string) value) => HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(value.Item1),
            StringComparer.OrdinalIgnoreCase.GetHashCode(value.Item2));
    }
}



