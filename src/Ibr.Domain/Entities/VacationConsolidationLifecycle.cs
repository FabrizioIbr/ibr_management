namespace Ibr.Domain.Entities;

/// <summary>Reglas puras de estado y calendario del ciclo de consolidación vacacional.</summary>
public static class VacationConsolidationLifecycle
{
    public static DateOnly ConvalidationDueDate(DateOnly anniversaryDate, DateOnly consolidatedAt)
    {
        var anniversaryDue = anniversaryDate.AddDays(2);
        var postCloseDue = consolidatedAt.AddDays(1);
        return anniversaryDue > postCloseDue ? anniversaryDue : postCloseDue;
    }

    public static bool CanTransition(string current, string next) => current switch
    {
        VacationConsolidationTrackingStatus.PendingEvidence => next is
            VacationConsolidationTrackingStatus.PendingEvidence or
            VacationConsolidationTrackingStatus.PendingConvalidation or
            VacationConsolidationTrackingStatus.EvidenceConflict or
            VacationConsolidationTrackingStatus.ReviewRequired,
        VacationConsolidationTrackingStatus.PendingConvalidation => next is
            VacationConsolidationTrackingStatus.PendingConvalidation or
            VacationConsolidationTrackingStatus.Validated or
            VacationConsolidationTrackingStatus.EvidenceConflict or
            VacationConsolidationTrackingStatus.ReviewRequired,
        VacationConsolidationTrackingStatus.Validated => next is
            VacationConsolidationTrackingStatus.Validated or
            VacationConsolidationTrackingStatus.ReviewRequired or
            VacationConsolidationTrackingStatus.EvidenceConflict,
        VacationConsolidationTrackingStatus.EvidenceConflict => next is
            VacationConsolidationTrackingStatus.EvidenceConflict or
            VacationConsolidationTrackingStatus.PendingEvidence or
            VacationConsolidationTrackingStatus.PendingConvalidation,
        VacationConsolidationTrackingStatus.ReviewRequired => next is
            VacationConsolidationTrackingStatus.ReviewRequired or
            VacationConsolidationTrackingStatus.PendingConvalidation or
            VacationConsolidationTrackingStatus.Validated,
        _ => false,
    };

    public static void Transition(VacationConsolidationTracking tracking, string next)
    {
        ArgumentNullException.ThrowIfNull(tracking);
        if (!CanTransition(tracking.Status, next))
            throw new InvalidOperationException($"Transición de consolidación no permitida: {tracking.Status} → {next}.");
        tracking.Status = next;
    }
}
