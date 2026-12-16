namespace Ibr.Application.Vacations;

/// <summary>Sugerencia de asignacion FIFO para una solicitud (bolsa, periodo y dias).</summary>
public sealed record VacationDraftSuggestionDto(
    string Bag,
    string? Period,
    decimal Days,
    bool EsAdelantada);
