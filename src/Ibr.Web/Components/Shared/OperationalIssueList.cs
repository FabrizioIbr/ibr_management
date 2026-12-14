namespace Ibr.Web.Components.Shared;

/// <summary>Datos de presentación para colas operativas. Usado por Remuneraciones y disponible para futuras colas de iBr EKOS.</summary>
public sealed record OperationalIssueFilter(string Value, string Label);

public sealed record OperationalIssueEntry<TItem>(
    string Id,
    string Type,
    string Description,
    string Priority,
    string Confidence,
    string Status,
    decimal? Days,
    string? Period,
    TItem Item);

public sealed record OperationalIssueGroup<TItem>(
    int EmployeeId,
    string EmployeeName,
    string? DocumentNumber,
    IReadOnlyList<OperationalIssueEntry<TItem>> Issues);
