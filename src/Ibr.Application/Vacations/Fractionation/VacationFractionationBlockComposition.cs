namespace Ibr.Application.Vacations.Fractionation;

/// <summary>Composición para presentar el estado real de un bloque sin sumar dos veces planes vinculados a solicitudes.</summary>
public sealed record VacationFractionationBlockComposition(
    decimal Taken,
    decimal ConfirmedInBuk,
    decimal RequestedInBuk,
    decimal Planned,
    decimal Available)
{
    public decimal Committed => Taken + ConfirmedInBuk + RequestedInBuk + Planned;

    public static VacationFractionationBlockComposition From(
        VacationFractionationBlockState state,
        IReadOnlyList<VacationFractionationPlanned>? plannedRows = null)
    {
        var requestedInBuk = (plannedRows ?? [])
            .Where(row => row.Block == state.Block
                          && IsPendingRequest(row.LinkedRequestStatus)
                          && row.Attribution != VacationFractionationAttribution.Unresolved)
            .Sum(row => row.Days);

        requestedInBuk = Math.Min(Math.Max(0m, state.Planned), requestedInBuk);
        return new VacationFractionationBlockComposition(
            Math.Max(0m, state.Taken),
            Math.Max(0m, state.Reserved),
            requestedInBuk,
            Math.Max(0m, state.Planned - requestedInBuk),
            Math.Max(0m, state.Pending));
    }

    private static bool IsPendingRequest(string? status) => status?.Trim().ToLowerInvariant() is
        "submitted" or "pre_approved" or "signature_required";
}
