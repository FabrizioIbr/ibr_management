namespace Ibr.Application.Vacations.Fractionation;

public enum VacationFractionationPolicy
{
    FixedFlexible7815,
    LegacyFlexible,
    CustomEntitlement,
    ReviewRequired
}

public enum VacationFractionationBlock
{
    Fixed7,
    Fixed8,
    Flexible,
    Unclassified
}

public enum VacationExpiredPolicy
{
    Freeze,
    Carry
}

public enum VacationFractionationAttribution
{
    Inferred,
    Confirmed,
    Unresolved
}

public enum VacationFractionationIssueType
{
    HistoricalIncompatible,
    PostAdoptionConflict,
    SpecialEntitlement,
    IdentityAmbiguous,
    NegativeBalance,
    InsufficientEvidence,
    ReservationConflict,
    PersistedPolicyConflict
}

public enum VacationFractionationFunctionalState
{
    Consolidated,
    PendingConsolidation,
    ExpiredFreeze,
    ExpiredCarry,
    IdentityAmbiguous,
    ReviewRequired
}

public sealed record VacationFractionationConsumption(
    int VacationId,
    string? VinculoLaboralId,
    string? EarningPeriodId,
    string? Period,
    decimal EffectiveDays,
    decimal RequestDays,
    DateOnly StartDate,
    DateOnly EndDate,
    bool IsApproved,
    bool IsExecuted,
    bool IsReserved,
    bool IsReversed,
    bool IsCompleteInPeriod,
    VacationFractionationBlock? ConfirmedBlock = null);

public sealed record VacationFractionationReservation(
    int VacationId,
    string? VinculoLaboralId,
    string? EarningPeriodId,
    string? Period,
    VacationFractionationBlock Block,
    decimal Days,
    DateOnly StartDate,
    DateOnly EndDate,
    VacationFractionationAttribution Attribution = VacationFractionationAttribution.Inferred,
    bool HasCompleteIdentity = true,
    bool IsContinuous = true,
    bool IsCompleteInPeriod = true);

public sealed record VacationFractionationPlanned(
    int VacationId,
    string? VinculoLaboralId,
    string? EarningPeriodId,
    string? Period,
    VacationFractionationBlock Block,
    decimal Days,
    DateOnly StartDate,
    DateOnly EndDate,
    VacationFractionationAttribution Attribution = VacationFractionationAttribution.Inferred,
    bool HasCompleteIdentity = true,
    bool IsContinuous = true,
    bool IsCompleteInPeriod = true,
    string? LinkedRequestStatus = null);

public sealed record VacationFractionationPeriodInput(
    int EmployeeId,
    string VinculoLaboralId,
    string EarningPeriodId,
    string Period,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateOnly AsOf,
    DateOnly TransitionCutoff,
    bool IsConsolidated,
    bool IsInAccrual,
    bool IsExpired,
    decimal NominalEntitlement,
    decimal RecognizedEntitlement,
    decimal AccountingTakenDays,
    decimal CompensatedDays,
    decimal AdvancedDays,
    decimal AccountingPendingBalance,
    decimal ExpiredBalance,
    VacationExpiredPolicy ExpiredPolicy,
    bool HasSufficientIdentity,
    VacationFractionationPolicy? ExplicitPolicy = null,
    string? ExplicitPolicyReason = null,
    decimal? CustomEntitlement = null,
    IReadOnlyList<VacationFractionationConsumption>? Consumptions = null,
    IReadOnlyList<VacationFractionationReservation>? Reservations = null,
    IReadOnlyList<VacationFractionationPlanned>? Planned = null,
    DateTime? PolicyAdoptedAt = null);

public sealed record VacationFractionationIssue(
    VacationFractionationIssueType Type,
    string Detail);

public sealed record VacationFractionationBlockState(
    VacationFractionationBlock Block,
    decimal Capacity,
    decimal Taken,
    decimal Purchased,
    decimal Reserved,
    decimal Planned,
    decimal Pending,
    decimal InferredReserved = 0m,
    decimal ConfirmedReserved = 0m,
    decimal UnresolvedReserved = 0m,
    decimal InferredPlanned = 0m,
    decimal ConfirmedPlanned = 0m,
    decimal UnresolvedPlanned = 0m);

public sealed record VacationFractionationDiagnostic(
    int EmployeeId,
    string VinculoLaboralId,
    string EarningPeriodId,
    string Period,
    VacationFractionationPolicy Policy,
    string PolicyReason,
    decimal NominalEntitlement,
    decimal RecognizedEntitlement,
    decimal FlexibleCapacity,
    decimal DecimalResidue,
    VacationFractionationBlockState Fixed7,
    VacationFractionationBlockState Fixed8,
    VacationFractionationBlockState Flexible,
    decimal AccountingPendingBalance,
    decimal PlanifiableBalance,
    decimal PurchasableFlexible,
    bool IsAvailableForPlanning,
    bool IsInAccrual,
    IReadOnlyList<VacationFractionationIssue> Issues,
    DateOnly? PeriodStart = null,
    DateOnly? PeriodEnd = null,
    bool IsPolicyPersisted = false,
    VacationFractionationFunctionalState FunctionalState = VacationFractionationFunctionalState.Consolidated,
    decimal ProjectedAvailability = 0m,
    decimal EffectiveCommitments = 0m,
    decimal AuthorizedAvailability = 0m,
    decimal ProjectedFixed7Pending = 0m,
    decimal ProjectedFixed8Pending = 0m,
    decimal ProjectedFlexiblePending = 0m,
    int ExecutableDaysAvailable = 0,
    DateOnly? ExpirationDate = null,
    decimal AdvancedDays = 0m,
    IReadOnlyList<VacationFractionationReservation>? Reservations = null,
    IReadOnlyList<VacationFractionationPlanned>? Planned = null,
    VacationExpiredPolicy ExpiredPolicy = VacationExpiredPolicy.Carry);

public sealed record VacationFractionationDistributionLeg(
    VacationFractionationBlock Block,
    int Days,
    int FromDay,
    int ToDay);

public sealed record VacationFractionationDistribution(
    VacationFractionationPolicy Policy,
    IReadOnlyList<VacationFractionationDistributionLeg> Legs,
    string Rationale)
{
    public int TotalDays => Legs.Sum(leg => leg.Days);
}

public sealed record VacationFractionationSimulationResult(
    int RequestedDays,
    VacationFractionationDiagnostic Diagnostic,
    IReadOnlyList<VacationFractionationDistribution> ValidDistributions,
    string? RejectionReason)
{
    public bool HasValidDistribution => ValidDistributions.Count > 0;
}

public sealed record VacationFractionationValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors);

/// <summary>
/// Motor funcional del fraccionamiento vacacional 7-8-15. No escribe ni reproyecta el Ledger:
/// interpreta derechos, consumos, reservas y compras ya reconocidos para producir diagnóstico,
/// simulación y validación de distribuciones válidas.
/// </summary>
public static class VacationFractionationEngine
{
    private const decimal Tolerance = 0.00005m;
    private const decimal Fixed7 = 7m;
    private const decimal Fixed8 = 8m;
    private const decimal FixedTotal = 15m;

    public static VacationFractionationDiagnostic BuildDiagnostic(VacationFractionationPeriodInput input) =>
        BuildDiagnostic(input, calculateProjection: true);

    private static VacationFractionationDiagnostic BuildDiagnostic(
        VacationFractionationPeriodInput input,
        bool calculateProjection)
    {
        ArgumentNullException.ThrowIfNull(input);

        var issues = new List<VacationFractionationIssue>();
        var consumed = (input.Consumptions ?? [])
            .Where(row => row.IsApproved && row.IsExecuted && !row.IsReversed && !row.IsReserved)
            .OrderBy(row => row.StartDate)
            .ThenBy(row => row.VacationId)
            .ToList();
        var executedVacationIds = consumed
            .Where(row => row.IsCompleteInPeriod && row.EffectiveDays > 0m)
            .Select(row => row.VacationId)
            .ToHashSet();

        var recognizedFixedIds = new HashSet<int>();
        var recognizedFixed7 = false;
        var recognizedFixed8 = false;
        foreach (var row in consumed)
        {
            if (!row.IsCompleteInPeriod || row.EffectiveDays <= 0m) continue;

            if (row.ConfirmedBlock == VacationFractionationBlock.Fixed7
                && !recognizedFixed7
                && row.EffectiveDays == Fixed7)
            {
                recognizedFixed7 = true;
                recognizedFixedIds.Add(row.VacationId);
                continue;
            }
            if (row.ConfirmedBlock == VacationFractionationBlock.Fixed8
                && !recognizedFixed8
                && row.EffectiveDays == Fixed8)
            {
                recognizedFixed8 = true;
                recognizedFixedIds.Add(row.VacationId);
                continue;
            }

            if (row.EffectiveDays == Fixed7 && !recognizedFixed7)
            {
                recognizedFixed7 = true;
                recognizedFixedIds.Add(row.VacationId);
                continue;
            }
            if (row.EffectiveDays == Fixed8 && !recognizedFixed8)
            {
                recognizedFixed8 = true;
                recognizedFixedIds.Add(row.VacationId);
            }
        }

        var fixed7Taken = recognizedFixed7 ? Fixed7 : 0m;
        var fixed8Taken = recognizedFixed8 ? Fixed8 : 0m;

        var policy = ResolvePolicy(input, consumed, recognizedFixedIds, fixed7Taken + fixed8Taken, issues);
        if (!input.HasSufficientIdentity
            && issues.All(issue => issue.Type != VacationFractionationIssueType.IdentityAmbiguous))
            issues.Add(new VacationFractionationIssue(VacationFractionationIssueType.IdentityAmbiguous,
                "La identidad laboral actual no permite usar la política persistida."));
        if (input.ExplicitPolicy == VacationFractionationPolicy.FixedFlexible7815
            && input.IsConsolidated && input.RecognizedEntitlement < FixedTotal)
            issues.Add(new VacationFractionationIssue(VacationFractionationIssueType.SpecialEntitlement,
                "El derecho reconocido cambió por debajo de 15 días; se conserva la política y se bloquea la disponibilidad para revisión."));
        if (input.ExplicitPolicy == VacationFractionationPolicy.CustomEntitlement
            && input.CustomEntitlement != input.RecognizedEntitlement)
            issues.Add(new VacationFractionationIssue(VacationFractionationIssueType.SpecialEntitlement,
                "El derecho reconocido ya no coincide con el derecho especial adoptado; requiere revisión."));
        if (input.ExplicitPolicy == VacationFractionationPolicy.FixedFlexible7815
            && input.IsConsolidated && input.RecognizedEntitlement >= FixedTotal)
        {
            var flexibleCapacityAtCurrentRight = input.RecognizedEntitlement - FixedTotal;
            var flexibleTakenAtCurrentRight = Math.Max(0m, input.AccountingTakenDays - fixed7Taken - fixed8Taken);
            var availableFlexibleAtCurrentRight = Math.Max(0m,
                flexibleCapacityAtCurrentRight - Math.Max(0m, input.CompensatedDays));
            if (flexibleTakenAtCurrentRight > availableFlexibleAtCurrentRight + Tolerance)
            {
                var adoptedDate = input.PolicyAdoptedAt is { } adoptedAt
                    ? DateOnly.FromDateTime(adoptedAt)
                    : input.TransitionCutoff;
                var postAdoptionTaken = consumed.Where(row => !recognizedFixedIds.Contains(row.VacationId)
                        && row.EndDate >= adoptedDate)
                    .Sum(row => Math.Max(0m, row.EffectiveDays));
                var hasUndatedOrHistoricalExcess = postAdoptionTaken + Tolerance < flexibleTakenAtCurrentRight;
                issues.Add(new VacationFractionationIssue(
                    hasUndatedOrHistoricalExcess
                        ? VacationFractionationIssueType.PersistedPolicyConflict
                        : VacationFractionationIssueType.PostAdoptionConflict,
                    hasUndatedOrHistoricalExcess
                        ? "El derecho cambiado deja consumos históricos incompatibles con la política persistida; no se reinterpretan automáticamente."
                        : "Los consumos posteriores a la adopción exceden la capacidad flexible recalculada; se conserva la política y se requiere revisión."));
            }
        }
        if (policy == VacationFractionationPolicy.LegacyFlexible)
        {
            fixed7Taken = 0m;
            fixed8Taken = 0m;
        }

        var flexibleTaken = Math.Max(0m, input.AccountingTakenDays - fixed7Taken - fixed8Taken);
        var purchased = Math.Max(0m, input.CompensatedDays);

        var (fixed7Capacity, fixed8Capacity, flexibleCapacity) = policy switch
        {
            VacationFractionationPolicy.FixedFlexible7815 => (Fixed7, Fixed8, Math.Max(0m, input.RecognizedEntitlement - FixedTotal)),
            VacationFractionationPolicy.LegacyFlexible => (0m, 0m, Math.Max(0m, input.RecognizedEntitlement)),
            VacationFractionationPolicy.CustomEntitlement => (0m, 0m, Math.Max(0m, input.CustomEntitlement ?? input.RecognizedEntitlement)),
            _ => (0m, 0m, 0m)
        };

        if (policy == VacationFractionationPolicy.LegacyFlexible)
            purchased = Math.Min(purchased, flexibleCapacity);
        if (policy == VacationFractionationPolicy.CustomEntitlement)
            purchased = 0m;

        var reservations = new List<VacationFractionationReservation>();
        var unresolvedReservationDays = 0m;
        foreach (var row in input.Reservations ?? [])
        {
            if (executedVacationIds.Contains(row.VacationId)) continue;
            if (row.Attribution == VacationFractionationAttribution.Unresolved
                || !row.HasCompleteIdentity
                || !row.IsContinuous
                || !row.IsCompleteInPeriod
                || row.Block == VacationFractionationBlock.Unclassified
                || row.Days <= 0m)
            {
                unresolvedReservationDays += Math.Max(0m, row.Days);
                continue;
            }

            var block = row.Block;
            if (row.Attribution == VacationFractionationAttribution.Inferred
                && block is VacationFractionationBlock.Fixed7 or VacationFractionationBlock.Fixed8)
            {
                if (policy != VacationFractionationPolicy.FixedFlexible7815)
                {
                    block = VacationFractionationBlock.Flexible;
                }
                else
                {
                    var fixedRemaining = block == VacationFractionationBlock.Fixed7
                        ? fixed7Capacity - fixed7Taken - SumBlock(reservations, VacationFractionationBlock.Fixed7)
                        : fixed8Capacity - fixed8Taken - SumBlock(reservations, VacationFractionationBlock.Fixed8);
                    if (fixedRemaining < row.Days)
                    {
                        var flexibleRemaining = flexibleCapacity - purchased - flexibleTaken
                                                - SumBlock(reservations, VacationFractionationBlock.Flexible);
                        if (flexibleRemaining + Tolerance >= row.Days)
                        {
                            block = VacationFractionationBlock.Flexible;
                        }
                        else
                        {
                            unresolvedReservationDays += row.Days;
                            continue;
                        }
                    }
                }
            }

            if (block is VacationFractionationBlock.Fixed7 or VacationFractionationBlock.Fixed8)
            {
                var expected = block == VacationFractionationBlock.Fixed7 ? Fixed7 : Fixed8;
                if (row.Days != expected)
                {
                    unresolvedReservationDays += row.Days;
                    continue;
                }
            }

            reservations.Add(row with { Block = block });
        }

        var planned = new List<VacationFractionationPlanned>();
        var unresolvedPlannedDays = 0m;
        foreach (var row in input.Planned ?? [])
        {
            if (row.Attribution == VacationFractionationAttribution.Unresolved
                || !row.HasCompleteIdentity
                || !row.IsContinuous
                || !row.IsCompleteInPeriod
                || row.Block == VacationFractionationBlock.Unclassified
                || row.Days <= 0m)
            {
                unresolvedPlannedDays += Math.Max(0m, row.Days);
                continue;
            }

            var block = row.Block;
            if (row.Attribution == VacationFractionationAttribution.Inferred
                && block is VacationFractionationBlock.Fixed7 or VacationFractionationBlock.Fixed8)
            {
                if (policy != VacationFractionationPolicy.FixedFlexible7815)
                {
                    block = VacationFractionationBlock.Flexible;
                }
                else
                {
                    var fixedRemaining = block == VacationFractionationBlock.Fixed7
                        ? fixed7Capacity - fixed7Taken
                          - SumBlock(reservations, VacationFractionationBlock.Fixed7)
                          - SumBlock(planned, VacationFractionationBlock.Fixed7)
                        : fixed8Capacity - fixed8Taken
                          - SumBlock(reservations, VacationFractionationBlock.Fixed8)
                          - SumBlock(planned, VacationFractionationBlock.Fixed8);
                    if (fixedRemaining < row.Days)
                    {
                        var flexibleRemaining = flexibleCapacity - purchased - flexibleTaken
                                                - SumBlock(reservations, VacationFractionationBlock.Flexible)
                                                - SumBlock(planned, VacationFractionationBlock.Flexible);
                        if (flexibleRemaining + Tolerance >= row.Days)
                        {
                            block = VacationFractionationBlock.Flexible;
                        }
                        else
                        {
                            unresolvedPlannedDays += row.Days;
                            continue;
                        }
                    }
                }
            }

            if (block is VacationFractionationBlock.Fixed7 or VacationFractionationBlock.Fixed8)
            {
                var expected = block == VacationFractionationBlock.Fixed7 ? Fixed7 : Fixed8;
                if (row.Days != expected)
                {
                    unresolvedPlannedDays += row.Days;
                    continue;
                }
            }

            planned.Add(row with { Block = block });
        }

        var fixed7Reserved = SumBlock(reservations, VacationFractionationBlock.Fixed7);
        var fixed8Reserved = SumBlock(reservations, VacationFractionationBlock.Fixed8);
        var flexibleReserved = SumBlock(reservations, VacationFractionationBlock.Flexible);
        var fixed7Planned = SumBlock(planned, VacationFractionationBlock.Fixed7);
        var fixed8Planned = SumBlock(planned, VacationFractionationBlock.Fixed8);
        var flexiblePlanned = SumBlock(planned, VacationFractionationBlock.Flexible);

        var fixed7Pending = Math.Max(0m, fixed7Capacity - fixed7Taken - fixed7Reserved - fixed7Planned);
        var fixed8Pending = Math.Max(0m, fixed8Capacity - fixed8Taken - fixed8Reserved - fixed8Planned);
        var flexiblePending = Math.Max(0m, flexibleCapacity - purchased - flexibleTaken - flexibleReserved - flexiblePlanned);

        var expired = Math.Max(0m, input.ExpiredBalance);
        var planifiable = input.ExpiredPolicy == VacationExpiredPolicy.Freeze
            ? Math.Max(0m, input.AccountingPendingBalance - expired)
            : Math.Max(0m, input.AccountingPendingBalance);
        var availableForPlanning = input.IsConsolidated
                                  && !input.IsInAccrual
                                  && planifiable > Tolerance
                                  && policy is VacationFractionationPolicy.FixedFlexible7815
                                      or VacationFractionationPolicy.LegacyFlexible
                                      or VacationFractionationPolicy.CustomEntitlement;

        if (input.AccountingPendingBalance < -Tolerance)
        {
            issues.Add(new VacationFractionationIssue(
                VacationFractionationIssueType.NegativeBalance,
                $"Saldo contable negativo {input.AccountingPendingBalance:0.####}; no se ofrece disponibilidad artificial."));
            availableForPlanning = false;
        }

        if (input.RecognizedEntitlement < -Tolerance)
        {
            issues.Add(new VacationFractionationIssue(
                VacationFractionationIssueType.NegativeBalance,
                $"Derecho reconocido negativo {input.RecognizedEntitlement:0.####}; requiere conciliación de origen."));
            availableForPlanning = false;
        }

        if (unresolvedReservationDays > Tolerance || unresolvedPlannedDays > Tolerance)
        {
            issues.Add(new VacationFractionationIssue(
                VacationFractionationIssueType.ReservationConflict,
                $"Hay {unresolvedReservationDays + unresolvedPlannedDays:0.####} días reservados/planificados " +
                "sin atribución completa; no se inventa disponibilidad."));
            availableForPlanning = false;
        }

        if (fixed7Reserved > Math.Max(0m, fixed7Capacity - fixed7Taken) + Tolerance
            || fixed8Reserved > Math.Max(0m, fixed8Capacity - fixed8Taken) + Tolerance
            || fixed7Planned > Math.Max(0m, fixed7Capacity - fixed7Taken - fixed7Reserved) + Tolerance
            || fixed8Planned > Math.Max(0m, fixed8Capacity - fixed8Taken - fixed8Reserved) + Tolerance
            || flexibleReserved > Math.Max(0m, flexibleCapacity - purchased - flexibleTaken) + Tolerance
            || flexiblePlanned > Math.Max(0m,
                flexibleCapacity - purchased - flexibleTaken - flexibleReserved) + Tolerance)
        {
            issues.Add(new VacationFractionationIssue(
                VacationFractionationIssueType.ReservationConflict,
                "Una reserva o planificación fija excede el bloque disponible; requiere revisión."));
            availableForPlanning = false;
        }

        if (issues.Any(issue => issue.Type is VacationFractionationIssueType.InsufficientEvidence
            or VacationFractionationIssueType.IdentityAmbiguous
            or VacationFractionationIssueType.SpecialEntitlement
            or VacationFractionationIssueType.PersistedPolicyConflict))
            availableForPlanning = false;

        if (issues.Any(issue => issue.Type == VacationFractionationIssueType.PostAdoptionConflict))
            availableForPlanning = false;

        if (policy == VacationFractionationPolicy.ReviewRequired)
            availableForPlanning = false;

        var remainingByPolicy = fixed7Pending + fixed8Pending + flexiblePending;
        var authorizedAvailability = availableForPlanning
            ? Math.Max(0m, Math.Min(planifiable, remainingByPolicy))
            : 0m;
        var diagnostic = new VacationFractionationDiagnostic(
            input.EmployeeId,
            input.VinculoLaboralId,
            input.EarningPeriodId,
            input.Period,
            policy,
            input.ExplicitPolicyReason ?? PolicyReason(input, policy),
            input.NominalEntitlement,
            input.RecognizedEntitlement,
            flexibleCapacity,
            Math.Max(0m, flexibleCapacity - decimal.Truncate(flexibleCapacity)),
            new VacationFractionationBlockState(
                VacationFractionationBlock.Fixed7, fixed7Capacity, fixed7Taken, 0m,
                fixed7Reserved, fixed7Planned, fixed7Pending,
                SumAttribution(reservations, VacationFractionationBlock.Fixed7, VacationFractionationAttribution.Inferred),
                SumAttribution(reservations, VacationFractionationBlock.Fixed7, VacationFractionationAttribution.Confirmed),
                SumAttribution(reservations, VacationFractionationBlock.Fixed7, VacationFractionationAttribution.Unresolved),
                SumAttribution(planned, VacationFractionationBlock.Fixed7, VacationFractionationAttribution.Inferred),
                SumAttribution(planned, VacationFractionationBlock.Fixed7, VacationFractionationAttribution.Confirmed),
                SumAttribution(planned, VacationFractionationBlock.Fixed7, VacationFractionationAttribution.Unresolved)),
            new VacationFractionationBlockState(
                VacationFractionationBlock.Fixed8, fixed8Capacity, fixed8Taken, 0m,
                fixed8Reserved, fixed8Planned, fixed8Pending,
                SumAttribution(reservations, VacationFractionationBlock.Fixed8, VacationFractionationAttribution.Inferred),
                SumAttribution(reservations, VacationFractionationBlock.Fixed8, VacationFractionationAttribution.Confirmed),
                SumAttribution(reservations, VacationFractionationBlock.Fixed8, VacationFractionationAttribution.Unresolved),
                SumAttribution(planned, VacationFractionationBlock.Fixed8, VacationFractionationAttribution.Inferred),
                SumAttribution(planned, VacationFractionationBlock.Fixed8, VacationFractionationAttribution.Confirmed),
                SumAttribution(planned, VacationFractionationBlock.Fixed8, VacationFractionationAttribution.Unresolved)),
            new VacationFractionationBlockState(
                VacationFractionationBlock.Flexible, flexibleCapacity, flexibleTaken, purchased,
                flexibleReserved, flexiblePlanned, flexiblePending,
                SumAttribution(reservations, VacationFractionationBlock.Flexible, VacationFractionationAttribution.Inferred),
                SumAttribution(reservations, VacationFractionationBlock.Flexible, VacationFractionationAttribution.Confirmed),
                SumAttribution(reservations, VacationFractionationBlock.Flexible, VacationFractionationAttribution.Unresolved),
                SumAttribution(planned, VacationFractionationBlock.Flexible, VacationFractionationAttribution.Inferred),
                SumAttribution(planned, VacationFractionationBlock.Flexible, VacationFractionationAttribution.Confirmed),
                SumAttribution(planned, VacationFractionationBlock.Flexible, VacationFractionationAttribution.Unresolved)),
            input.AccountingPendingBalance,
            planifiable,
            flexiblePending,
            availableForPlanning,
            input.IsInAccrual || !input.IsConsolidated,
            issues,
            input.PeriodStart,
            input.PeriodEnd,
            FunctionalState: ResolveFunctionalState(input, policy, issues),
            EffectiveCommitments: fixed7Reserved + fixed8Reserved + flexibleReserved
                                  + fixed7Planned + fixed8Planned + flexiblePlanned,
            AuthorizedAvailability: authorizedAvailability,
            ExecutableDaysAvailable: decimal.ToInt32(decimal.Truncate(authorizedAvailability)),
            ExpiredPolicy: input.ExpiredPolicy);

        if (!calculateProjection
            || policy == VacationFractionationPolicy.ReviewRequired
            || issues.Any(issue => issue.Type is VacationFractionationIssueType.NegativeBalance
                or VacationFractionationIssueType.IdentityAmbiguous
                or VacationFractionationIssueType.InsufficientEvidence
                or VacationFractionationIssueType.PostAdoptionConflict
                or VacationFractionationIssueType.PersistedPolicyConflict
                or VacationFractionationIssueType.SpecialEntitlement))
            return diagnostic;

        // El escenario proyectado consolida el derecho nominal del período en devengo. Se
        // reutilizan consumos y compromisos del mismo período para no tratar el nominal como saldo.
        var projectedInput = input with
        {
            IsConsolidated = true,
            IsInAccrual = false,
            IsExpired = false,
            RecognizedEntitlement = input.IsConsolidated
                ? input.RecognizedEntitlement
                : input.NominalEntitlement,
            ExpiredBalance = 0m,
            ExpiredPolicy = VacationExpiredPolicy.Carry,
            ExplicitPolicy = input.ExplicitPolicy ?? policy
        };
        var projected = BuildDiagnostic(projectedInput, calculateProjection: false);
        var projectedAvailability = Math.Max(0m,
            projected.Fixed7.Pending + projected.Fixed8.Pending + projected.Flexible.Pending);
        if (projected.Issues.Any(issue => issue.Type == VacationFractionationIssueType.ReservationConflict))
            projectedAvailability = 0m;
        return diagnostic with
        {
            ProjectedAvailability = projectedAvailability,
            EffectiveCommitments = Math.Max(diagnostic.EffectiveCommitments, projected.EffectiveCommitments),
            ProjectedFixed7Pending = projected.Fixed7.Pending,
            ProjectedFixed8Pending = projected.Fixed8.Pending,
            ProjectedFlexiblePending = projected.Flexible.Pending
        };
    }

    public static VacationFractionationSimulationResult Simulate(
        VacationFractionationPeriodInput input,
        int requestedDays) =>
        Simulate(BuildDiagnostic(input), requestedDays);

    public static VacationFractionationSimulationResult Simulate(
        VacationFractionationDiagnostic diagnostic,
        int requestedDays)
    {
        if (requestedDays <= 0)
            return new(requestedDays, diagnostic, [], "La solicitud debe tener días mayores que cero.");

        if (!diagnostic.IsAvailableForPlanning)
            return new(requestedDays, diagnostic, [],
                "El período no tiene disponibilidad consolidada para planificar.");

        if (requestedDays > diagnostic.ExecutableDaysAvailable)
            return new(requestedDays, diagnostic, [],
                $"La solicitud física de {requestedDays} días excede los {diagnostic.ExecutableDaysAvailable} días enteros ejecutables; " +
                $"la cobertura contable disponible es {diagnostic.AuthorizedAvailability:0.####}.");

        var fixed7Available = diagnostic.Fixed7.Pending >= Fixed7;
        var fixed8Available = diagnostic.Fixed8.Pending >= Fixed8;
        var flexibleAvailable = Math.Max(0m, decimal.Truncate(diagnostic.Flexible.Pending));

        var fixedOptions = new List<(int Fixed7, int Fixed8)>();
        if (fixed7Available && fixed8Available) fixedOptions.Add((1, 1));
        if (fixed7Available) fixedOptions.Add((1, 0));
        if (fixed8Available) fixedOptions.Add((0, 1));
        fixedOptions.Add((0, 0));
        if (diagnostic.Policy == VacationFractionationPolicy.LegacyFlexible
            || diagnostic.Policy == VacationFractionationPolicy.CustomEntitlement)
        {
            fixedOptions = [(0, 0)];
        }

        var distributions = new List<VacationFractionationDistribution>();
        foreach (var option in fixedOptions.Distinct())
        {
            var fixedDays = option.Fixed7 * 7 + option.Fixed8 * 8;
            var flexibleDays = requestedDays - fixedDays;
            if (flexibleDays < 0) continue;
            if (flexibleDays > 0 && flexibleDays > flexibleAvailable) continue;

            var legs = new List<VacationFractionationDistributionLeg>();
            var cursor = 1;
            if (option.Fixed7 == 1)
            {
                legs.Add(new(VacationFractionationBlock.Fixed7, 7, cursor, cursor + 6));
                cursor += 7;
            }
            if (option.Fixed8 == 1)
            {
                legs.Add(new(VacationFractionationBlock.Fixed8, 8, cursor, cursor + 7));
                cursor += 8;
            }
            if (flexibleDays > 0)
            {
                legs.Add(new(VacationFractionationBlock.Flexible, flexibleDays, cursor, cursor + flexibleDays - 1));
            }

            distributions.Add(new VacationFractionationDistribution(
                diagnostic.Policy,
                legs,
                DescribeDistribution(option.Fixed7 == 1, option.Fixed8 == 1, flexibleDays)));
        }

        return distributions.Count == 0
            ? new(requestedDays, diagnostic, [], "No existe una distribución válida con los bloques pendientes y la capacidad flexible disponible.")
            : new(requestedDays, diagnostic, distributions, null);
    }

    public static VacationFractionationValidationResult Validate(
        VacationFractionationPeriodInput input,
        VacationFractionationDistribution distribution)
    {
        ArgumentNullException.ThrowIfNull(distribution);
        var errors = new List<string>();
        var diagnostic = BuildDiagnostic(input);

        if (!diagnostic.IsAvailableForPlanning)
            errors.Add("El período no tiene disponibilidad consolidada para planificar.");
        if (distribution.TotalDays > diagnostic.ExecutableDaysAvailable)
            errors.Add($"La solicitud física excede los {diagnostic.ExecutableDaysAvailable} días enteros ejecutables.");
        if (distribution.TotalDays <= 0)
            errors.Add("La distribución no contiene días.");
        if (distribution.Legs.Any(leg => leg.Days <= 0))
            errors.Add("Toda pierna debe tener días mayores que cero.");
        if (distribution.Legs.Any(leg => leg.FromDay <= 0 || leg.ToDay < leg.FromDay))
            errors.Add("Rango de días inválido.");

        var ordered = distribution.Legs.OrderBy(leg => leg.FromDay).ToList();
        for (var index = 1; index < ordered.Count; index++)
        {
            if (ordered[index].FromDay <= ordered[index - 1].ToDay)
                errors.Add("Los subrangos de la distribución se solapan.");
        }
        if (ordered.Count > 0 && ordered[0].FromDay != 1)
            errors.Add("La distribución debe iniciar en el día 1.");
        if (ordered.Count > 0 && ordered[^1].ToDay != distribution.TotalDays)
            errors.Add("La distribución debe cubrir exactamente el total solicitado.");

        foreach (var leg in distribution.Legs)
        {
            var pending = leg.Block switch
            {
                VacationFractionationBlock.Fixed7 => diagnostic.Fixed7.Pending,
                VacationFractionationBlock.Fixed8 => diagnostic.Fixed8.Pending,
                VacationFractionationBlock.Flexible => diagnostic.Flexible.Pending,
                _ => 0m
            };
            if (leg.Block is VacationFractionationBlock.Fixed7 or VacationFractionationBlock.Fixed8)
            {
                var expected = leg.Block == VacationFractionationBlock.Fixed7 ? Fixed7 : Fixed8;
                if (leg.Days != (int)expected)
                    errors.Add($"El bloque {leg.Block} solo puede asignarse completo ({expected:0} días).");
            }
            if (leg.Block is VacationFractionationBlock.Fixed7 or VacationFractionationBlock.Fixed8
                ? leg.Days > pending
                : leg.Days > pending + Tolerance)
                errors.Add($"El bloque {leg.Block} no tiene saldo suficiente: requiere {leg.Days:0}, pendiente {pending:0.####}.");
        }

        return new(errors.Count == 0, errors);
    }

    private static VacationFractionationPolicy ResolvePolicy(
        VacationFractionationPeriodInput input,
        IReadOnlyList<VacationFractionationConsumption> consumed,
        ISet<int> recognizedFixedIds,
        decimal fixedRecognized,
        ICollection<VacationFractionationIssue> issues)
    {
        if (input.ExplicitPolicy is { } explicitPolicy) return explicitPolicy;
        if (!input.HasSufficientIdentity)
        {
            issues.Add(new VacationFractionationIssue(
                VacationFractionationIssueType.IdentityAmbiguous,
                "Identidad laboral incompleta; no se puede atribuir la política."));
            return VacationFractionationPolicy.ReviewRequired;
        }
        // En devengo, Ganadas puede ser cero aunque el derecho ordinario proyectado sea 30.
        // Eso no convierte el período en derecho especial ni en una excepción.
        if (input.NominalEntitlement < FixedTotal
            || (input.IsConsolidated && input.RecognizedEntitlement < FixedTotal))
        {
            issues.Add(new VacationFractionationIssue(
                VacationFractionationIssueType.SpecialEntitlement,
                "Derecho nominal o reconocido inferior a 15 días; requiere política propia o revisión."));
            return VacationFractionationPolicy.ReviewRequired;
        }

        var flexibleTaken = Math.Max(0m, input.AccountingTakenDays - fixedRecognized);
        var entitlementForClassification = input.IsConsolidated
            ? input.RecognizedEntitlement
            : input.NominalEntitlement;
        var flexibleCapacity = Math.Max(0m, entitlementForClassification - FixedTotal);
        var availableFlexibleAfterPurchase = Math.Max(0m, flexibleCapacity - Math.Max(0m, input.CompensatedDays));
        if (flexibleTaken <= availableFlexibleAfterPurchase + Tolerance)
            return VacationFractionationPolicy.FixedFlexible7815;

        var postAdoptionTaken = consumed
            .Where(row => !recognizedFixedIds.Contains(row.VacationId)
                          && row.EndDate >= input.TransitionCutoff)
            .Sum(row => Math.Max(0m, row.EffectiveDays));
        var hasHistoricalEvidence = input.PeriodStart < input.TransitionCutoff
                                    || consumed.Any(row => !recognizedFixedIds.Contains(row.VacationId)
                                                           && row.EndDate < input.TransitionCutoff);

        if (postAdoptionTaken > availableFlexibleAfterPurchase + Tolerance)
        {
            issues.Add(new VacationFractionationIssue(
                VacationFractionationIssueType.PostAdoptionConflict,
                $"Consumos posteriores a la adopción ({postAdoptionTaken:0.####}) superan la capacidad " +
                $"flexible ({availableFlexibleAfterPurchase:0.####}); no se degrada la política a Legacy."));
            return VacationFractionationPolicy.FixedFlexible7815;
        }

        if (hasHistoricalEvidence)
        {
            issues.Add(new VacationFractionationIssue(
                VacationFractionationIssueType.HistoricalIncompatible,
                "El consumo histórico anterior a la adopción no es compatible con 7-8-15; " +
                "se conserva como flexible legado sin certificar incumplimiento."));
            return VacationFractionationPolicy.LegacyFlexible;
        }

        issues.Add(new VacationFractionationIssue(
            VacationFractionationIssueType.InsufficientEvidence,
            "No hay evidencia suficiente para distinguir consumo histórico de conflicto posterior a la adopción."));
        return VacationFractionationPolicy.FixedFlexible7815;
    }

    private static string PolicyReason(VacationFractionationPeriodInput input, VacationFractionationPolicy policy) =>
        policy switch
        {
            VacationFractionationPolicy.FixedFlexible7815 =>
                input.IsConsolidated
                    ? "Derecho consolidado compatible con 7 + 8 + flexible."
                    : "Derecho nominal proyectado; los bloques no son saldo disponible hasta consolidar.",
            VacationFractionationPolicy.LegacyFlexible =>
                "Transición histórica: consumo anterior a la adopción no compatible con 7-8-15; " +
                "se conserva flexible sin certificar incumplimiento.",
            VacationFractionationPolicy.CustomEntitlement =>
                "Derecho especial con política propia; no se impone 7-8-15.",
            _ => "Evidencia insuficiente o derecho especial; requiere revisión."
        };

    private static VacationFractionationFunctionalState ResolveFunctionalState(
        VacationFractionationPeriodInput input,
        VacationFractionationPolicy policy,
        IReadOnlyCollection<VacationFractionationIssue> issues)
    {
        if (!input.HasSufficientIdentity)
            return VacationFractionationFunctionalState.IdentityAmbiguous;
        if (!input.IsConsolidated || input.IsInAccrual)
            return VacationFractionationFunctionalState.PendingConsolidation;
        if (input.IsExpired)
            return input.ExpiredPolicy == VacationExpiredPolicy.Freeze
                ? VacationFractionationFunctionalState.ExpiredFreeze
                : VacationFractionationFunctionalState.ExpiredCarry;
        if (policy == VacationFractionationPolicy.ReviewRequired
            || issues.Any(issue => issue.Type is VacationFractionationIssueType.InsufficientEvidence
                or VacationFractionationIssueType.NegativeBalance
                or VacationFractionationIssueType.ReservationConflict
                or VacationFractionationIssueType.PostAdoptionConflict
                or VacationFractionationIssueType.PersistedPolicyConflict
                or VacationFractionationIssueType.SpecialEntitlement))
            return VacationFractionationFunctionalState.ReviewRequired;
        return VacationFractionationFunctionalState.Consolidated;
    }

    private static decimal SumBlock(IEnumerable<VacationFractionationReservation> rows, VacationFractionationBlock block) =>
        rows.Where(row => row.Block == block).Sum(row => Math.Max(0m, row.Days));

    private static decimal SumBlock(IEnumerable<VacationFractionationPlanned> rows, VacationFractionationBlock block) =>
        rows.Where(row => row.Block == block).Sum(row => Math.Max(0m, row.Days));

    private static decimal SumAttribution(
        IEnumerable<VacationFractionationReservation> rows,
        VacationFractionationBlock block,
        VacationFractionationAttribution attribution) =>
        rows.Where(row => row.Block == block && row.Attribution == attribution)
            .Sum(row => Math.Max(0m, row.Days));

    private static decimal SumAttribution(
        IEnumerable<VacationFractionationPlanned> rows,
        VacationFractionationBlock block,
        VacationFractionationAttribution attribution) =>
        rows.Where(row => row.Block == block && row.Attribution == attribution)
            .Sum(row => Math.Max(0m, row.Days));

    private static string DescribeDistribution(bool fixed7, bool fixed8, int flexible)
    {
        var parts = new List<string>();
        if (fixed7) parts.Add("7");
        if (fixed8) parts.Add("8");
        if (flexible > 0) parts.Add(flexible.ToString());
        return parts.Count == 0 ? "Sin distribución" : string.Join(" + ", parts);
    }
}
