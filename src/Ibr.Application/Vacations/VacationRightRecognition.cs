using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

/// <summary>
/// Interpreta derechos ganados sin volver a contar una transferencia a Legales_Vencidas como un
/// segundo devengo. La apertura expl�cita Opening:Derechos (y sus ajustes de regularizaci�n) puede
/// ser la �nica representaci�n disponible cuando C4 clasifica el derecho como vencido.
/// </summary>
public static class VacationRightRecognition
{
    public static decimal SumRecognizedEarned(
        string period,
        string vinculoLaboralId,
        string earningPeriodId,
        IReadOnlyList<VacationLedgerFinal> ledger,
        IReadOnlyList<VacationMovement> movements) =>
        SumRecognizedEarned(period,
            ledger.Where(row => Same(row.VinculoLaboralId, vinculoLaboralId)
                && HasEarningIdentity(row.Period, row.EarningPeriodId, period, earningPeriodId)).ToList(),
            movements.Where(row => Same(row.VinculoLaboralId, vinculoLaboralId)
                && HasEarningIdentity(row.Period, row.EarningPeriodId, period, earningPeriodId)).ToList());

    /// <summary>
    /// Reconoce el derecho del per�odo contractual aunque la etiqueta hist�rica del Ledger o del
    /// movimiento use el a�o calendario del inicio (por ejemplo 2023-2024 para el per�odo
    /// 2024-2025). La ventana contractual es la fuente de verdad; la etiqueta solo es compatible.
    /// </summary>
    public static decimal SumRecognizedEarned(
        VacationLaborPeriod targetPeriod,
        string vinculoLaboralId,
        IReadOnlyList<VacationLedgerFinal> ledger,
        IReadOnlyList<VacationMovement> movements)
    {
        ArgumentNullException.ThrowIfNull(targetPeriod);
        var linkMovements = movements.Where(row => Same(row.VinculoLaboralId, vinculoLaboralId)).ToList();
        bool LedgerMatches(VacationLedgerFinal row) =>
            Same(row.VinculoLaboralId, vinculoLaboralId)
            && (SamePeriod(row.Period, targetPeriod.Label)
                || SamePeriod(row.EarningPeriodId, targetPeriod.Label)
                || DatesMatchTarget(row.PeriodStartDate, row.PeriodEndDate, targetPeriod));
        bool MovementMatches(VacationMovement row) =>
            Same(row.VinculoLaboralId, vinculoLaboralId)
            && (SamePeriod(row.Period, targetPeriod.Label)
                || SamePeriod(row.EarningPeriodId, targetPeriod.Label)
                || DateInTarget(row.Date, targetPeriod));
        var legal = ledger.Where(row => row.IsCurrent && LedgerMatches(row)
                && row.BagType == VacationLedgerCategory.Legales)
            .Sum(row => row.EarnedDays);
        var hasExpiredOpeningRights = HasExpiredOpeningRights(targetPeriod.Label, linkMovements,
            movement => movement.State == VacationMovementState.Vigente,
            movement => movement.Period, movement => movement.EarningPeriodId,
            movement => movement.Bag, movement => movement.Type, movement => movement.SourceRecordKey,
            movement => movement.Id, movement => movement.ReversalOfMovementId,
            movement => movement.EmployeeId, movement => movement.Days,
            movement => movement.VinculoLaboralId, MovementMatches);
        if (!hasExpiredOpeningRights) return legal;

        var expired = ledger.Where(row => row.IsCurrent && LedgerMatches(row)
                && row.BagType == VacationLedgerCategory.LegalesVencidas)
            .Sum(row => row.EarnedDays);
        if (expired <= 0m) return legal;
        var laterLegalAdjustments = linkMovements.Where(movement => movement.State == VacationMovementState.Vigente
                && movement.Bag == VacationMovementBag.Legales
                && (movement.Type is VacationMovementType.Ajuste or VacationMovementType.Devengo)
                && MovementMatches(movement)
                && string.Equals(movement.SourceRecordKey, "Regularizacion:Derecho", StringComparison.OrdinalIgnoreCase)
                && !IsExactlyReversed(movement, linkMovements))
            .Sum(movement => movement.Days);
        return expired + laterLegalAdjustments;
    }

    private static bool DatesMatchTarget(DateOnly? start, DateOnly? end, VacationLaborPeriod target) =>
        start is { } actualStart
        && end is { } actualEnd
        && VacationAnnualWindowMatcher.Matches(actualStart, actualEnd, target);
    private static bool DateInTarget(DateOnly date, VacationLaborPeriod target) =>
        date >= target.Start && date <= target.End;

    /// <summary>Indica si una fila de Ledger cae en la ventana contractual o etiqueta compatible.</summary>
    public static bool MatchesPeriod(VacationLedgerFinal row, VacationLaborPeriod targetPeriod) =>
        SamePeriod(row.Period, targetPeriod.Label)
        || SamePeriod(row.EarningPeriodId, targetPeriod.Label)
        || DatesMatchTarget(row.PeriodStartDate, row.PeriodEndDate, targetPeriod);

    /// <summary>Indica si un movimiento cae en la ventana contractual o etiqueta compatible.</summary>
    public static bool MatchesPeriod(VacationMovement row, VacationLaborPeriod targetPeriod) =>
        SamePeriod(row.Period, targetPeriod.Label)
        || SamePeriod(row.EarningPeriodId, targetPeriod.Label)
        || DateInTarget(row.Date, targetPeriod);

    /// <summary>
    /// Distingue una ausencia de evidencia hist�rica de un derecho realmente cero. Si no existe
    /// fila de Ledger ni movimiento para el per�odo contractual, no se debe comparar contra Buk
    /// como si el Ledger hubiera reconocido 0.
    /// </summary>
    public static bool HasPeriodEvidence(
        VacationLaborPeriod targetPeriod,
        string vinculoLaboralId,
        IReadOnlyList<VacationLedgerFinal> ledger,
        IReadOnlyList<VacationMovement> movements) =>
        ledger.Any(row => row.IsCurrent && Same(row.VinculoLaboralId, vinculoLaboralId)
                && (SamePeriod(row.Period, targetPeriod.Label)
                    || SamePeriod(row.EarningPeriodId, targetPeriod.Label)
                    || DatesMatchTarget(row.PeriodStartDate, row.PeriodEndDate, targetPeriod)))
        || movements.Any(row => Same(row.VinculoLaboralId, vinculoLaboralId)
            && (SamePeriod(row.Period, targetPeriod.Label)
                || SamePeriod(row.EarningPeriodId, targetPeriod.Label)
                || DateInTarget(row.Date, targetPeriod)));

    public static decimal SumRecognizedEarned(
        string period,
        string vinculoLaboralId,
        string earningPeriodId,
        IReadOnlyList<VacationLedgerProjectionRow> projection,
        IReadOnlyList<VacationLedgerEntry> movements) =>
        SumRecognizedEarned(period,
            projection,
            movements.Where(row => Same(row.VinculoLaboralId, vinculoLaboralId)
                && HasEarningIdentity(row.Period, row.EarningPeriodId, period, earningPeriodId)).ToList());

    public static decimal SumRecognizedEarned(
        string period,
        IReadOnlyList<VacationLedgerFinal> ledger,
        IReadOnlyList<VacationMovement> movements)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(movements);
        var legal = ledger.Where(row => row.IsCurrent && SamePeriod(row.Period, period)
                && row.BagType == VacationLedgerCategory.Legales)
            .Sum(row => row.EarnedDays);
        var hasExpiredOpeningRights = HasExpiredOpeningRights(period, movements,
            movement => movement.State == VacationMovementState.Vigente,
            movement => movement.Period, movement => movement.EarningPeriodId,
            movement => movement.Bag, movement => movement.Type, movement => movement.SourceRecordKey,
            movement => movement.Id, movement => movement.ReversalOfMovementId,
            movement => movement.EmployeeId, movement => movement.Days,
            movement => movement.VinculoLaboralId);
        if (!hasExpiredOpeningRights) return legal;

        var expired = ledger.Where(row => row.IsCurrent && SamePeriod(row.Period, period)
                && row.BagType == VacationLedgerCategory.LegalesVencidas)
            .Sum(row => row.EarnedDays);
        if (expired <= 0m) return legal;
        var laterLegalAdjustments = movements.Where(movement => movement.State == VacationMovementState.Vigente
                && movement.Bag == VacationMovementBag.Legales
                && (movement.Type is VacationMovementType.Ajuste or VacationMovementType.Devengo)
                && SamePeriod(movement.Period, period)
                && string.Equals(movement.SourceRecordKey, "Regularizacion:Derecho", StringComparison.OrdinalIgnoreCase)
                && !IsExactlyReversed(movement, movements))
            .Sum(movement => movement.Days);
        return expired + laterLegalAdjustments;
    }

    public static decimal SumRecognizedEarned(
        string period,
        IReadOnlyList<VacationLedgerProjectionRow> projection,
        IReadOnlyList<VacationLedgerEntry> movements)
    {
        ArgumentNullException.ThrowIfNull(projection);
        ArgumentNullException.ThrowIfNull(movements);
        var legal = projection.Where(row => SamePeriod(row.Period, period)
                && row.BagType == VacationLedgerCategory.Legales)
            .Sum(row => row.Ganadas);
        var hasExpiredOpeningRights = HasExpiredOpeningRights(period, movements,
            movement => movement.IsActive,
            movement => movement.Period, movement => movement.EarningPeriodId,
            movement => movement.Bag, movement => movement.Type, movement => movement.SourceRecordKey,
            movement => movement.Id, movement => movement.ReversalOfMovementId,
            movement => movement.EmployeeId, movement => movement.Days,
            movement => movement.VinculoLaboralId);
        if (!hasExpiredOpeningRights) return legal;

        var expired = projection.Where(row => SamePeriod(row.Period, period)
                && row.BagType == VacationLedgerCategory.LegalesVencidas)
            .Sum(row => row.Ganadas);
        if (expired <= 0m) return legal;
        var laterLegalAdjustments = movements.Where(movement => movement.IsActive
                && movement.Bag == VacationMovementBag.Legales
                && (movement.Type is VacationMovementType.Ajuste or VacationMovementType.Devengo)
                && SamePeriod(movement.Period, period)
                && string.Equals(movement.SourceRecordKey, "Regularizacion:Derecho", StringComparison.OrdinalIgnoreCase)
                && !IsExactlyReversed(movement, movements))
            .Sum(movement => movement.Days);
        return expired + laterLegalAdjustments;
    }

    /// <summary>
    /// Variante para proyecciones hist�ricas que conserva la ventana contractual cuando la
    /// etiqueta del movimiento/proyecci�n usa el a�o calendario anterior.
    /// </summary>
    public static decimal SumRecognizedEarned(
        string period,
        string vinculoLaboralId,
        string earningPeriodId,
        IReadOnlyList<VacationLedgerProjectionRow> projection,
        IReadOnlyList<VacationLedgerEntry> movements,
        DateOnly? periodStart,
        DateOnly? periodEnd)
    {
        if (periodStart is not { } start || periodEnd is not { } end)
            return SumRecognizedEarned(period, vinculoLaboralId, earningPeriodId, projection, movements);

        var target = new VacationLaborPeriod(start, end, 0, period, false);
        var linkMovements = movements.Where(row => Same(row.VinculoLaboralId, vinculoLaboralId)).ToList();
        bool MovementMatches(VacationLedgerEntry row) =>
            SamePeriod(row.Period, period) || SamePeriod(row.EarningPeriodId, period)
            || (row.Date >= target.Start.AddDays(-1) && row.Date <= target.End.AddDays(1));
        var effectiveLabels = linkMovements.Where(MovementMatches)
            .SelectMany(row => new[] { row.Period, row.EarningPeriodId })
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool ProjectionMatches(VacationLedgerProjectionRow row) =>
            SamePeriod(row.Period, period) || effectiveLabels.Contains(row.Period.Trim());
        var legal = projection.Where(row => ProjectionMatches(row)
                && row.BagType == VacationLedgerCategory.Legales)
            .Sum(row => row.Ganadas);
        var hasExpiredOpeningRights = HasExpiredOpeningRights(period, linkMovements,
            movement => movement.IsActive,
            movement => movement.Period, movement => movement.EarningPeriodId,
            movement => movement.Bag, movement => movement.Type, movement => movement.SourceRecordKey,
            movement => movement.Id, movement => movement.ReversalOfMovementId,
            movement => movement.EmployeeId, movement => movement.Days,
            movement => movement.VinculoLaboralId, MovementMatches);
        if (!hasExpiredOpeningRights) return legal;
        var expired = projection.Where(row => ProjectionMatches(row)
                && row.BagType == VacationLedgerCategory.LegalesVencidas)
            .Sum(row => row.Ganadas);
        if (expired <= 0m) return legal;
        var laterLegalAdjustments = linkMovements.Where(movement => movement.IsActive
                && movement.Bag == VacationMovementBag.Legales
                && (movement.Type is VacationMovementType.Ajuste or VacationMovementType.Devengo)
                && MovementMatches(movement)
                && string.Equals(movement.SourceRecordKey, "Regularizacion:Derecho", StringComparison.OrdinalIgnoreCase)
                && !IsExactlyReversed(movement, linkMovements))
            .Sum(movement => movement.Days);
        return expired + laterLegalAdjustments;
    }

    private static bool HasExpiredOpeningRights<T>(
        string period,
        IReadOnlyList<T> movements,
        Func<T, bool> active,
        Func<T, string?> getPeriod,
        Func<T, string?> getEarningPeriod,
        Func<T, string?> getBag,
        Func<T, string> getType,
        Func<T, string?> getSourceKey,
        Func<T, int> getId,
        Func<T, int?> getReversalId,
        Func<T, int> getEmployeeId,
        Func<T, decimal> getDays,
        Func<T, string?> getLink,
        Func<T, bool>? inTargetPeriod = null)
    {
        return movements.Any(movement => active(movement)
            && ((inTargetPeriod?.Invoke(movement) ?? false)
                || SamePeriod(getPeriod(movement), period)
                || SamePeriod(getEarningPeriod(movement), period))
            && (Same(getBag(movement), VacationMovementBag.LegalesVencidas)
                || Same(getBag(movement), VacationMovementBag.Legales))
            && getType(movement) == VacationMovementType.Ajuste
            && (string.Equals(getSourceKey(movement), VacationOpeningComponent.Derechos, StringComparison.OrdinalIgnoreCase)
                || string.Equals(getSourceKey(movement), "Regularizacion:Derecho", StringComparison.OrdinalIgnoreCase))
            && !movements.Any(reversal => active(reversal)
                && getReversalId(reversal) == getId(movement)
                && getEmployeeId(reversal) == getEmployeeId(movement)
                && getDays(reversal) == -getDays(movement)
                && Same(getBag(reversal), getBag(movement))
                && (inTargetPeriod?.Invoke(reversal) == true
                    || SamePeriod(getPeriod(reversal), getPeriod(movement)))
                && Same(getLink(reversal), getLink(movement))));
    }

    public static bool IsExactlyReversed(VacationLedgerEntry original, IReadOnlyList<VacationLedgerEntry> movements) =>
        movements.Any(reversal => reversal.IsActive
            && reversal.ReversalOfMovementId == original.Id
            && reversal.EmployeeId == original.EmployeeId
            && reversal.Days == -original.Days
            && Same(reversal.Type, original.Type)
            && Same(reversal.Bag, original.Bag)
            && SamePeriod(reversal.Period, original.Period)
            && Same(reversal.EarningPeriodId, original.EarningPeriodId)
            && Same(reversal.VinculoLaboralId, original.VinculoLaboralId));

    public static bool IsExactlyReversed(VacationMovement original, IReadOnlyList<VacationMovement> movements) =>
        movements.Any(reversal => reversal.State == VacationMovementState.Vigente
            && reversal.ReversalOfMovementId == original.Id
            && reversal.EmployeeId == original.EmployeeId
            && reversal.Days == -original.Days
            && Same(reversal.Type, original.Type)
            && Same(reversal.Bag, original.Bag)
            && SamePeriod(reversal.Period, original.Period)
            && Same(reversal.EarningPeriodId, original.EarningPeriodId)
            && Same(reversal.VinculoLaboralId, original.VinculoLaboralId));

    private static bool SamePeriod(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool Same(string? left, string? right) =>
        string.Equals(left?.Trim() ?? string.Empty, right?.Trim() ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);

    private static bool HasEarningIdentity(string? period, string? earningPeriodId,
        string expectedPeriod, string expectedEarningPeriodId) =>
        string.IsNullOrWhiteSpace(earningPeriodId)
            ? SamePeriod(period, expectedPeriod)
            : SamePeriod(earningPeriodId, expectedEarningPeriodId);
}





