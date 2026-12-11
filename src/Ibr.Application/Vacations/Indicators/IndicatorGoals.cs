namespace Ibr.Application.Vacations.Indicators;

public sealed record IndicatorGoalsDto(
    DateOnly VigenteDesde,
    decimal ObjetivoPlanificacion,
    decimal ObjetivoRegistroBuk,
    decimal ObjetivoGoce,
    DateTime? CreadoEl = null,
    string? CreadoPor = null,
    string? Nota = null);

public interface IIndicatorGoalsService
{
    Task<IndicatorGoalsDto> GetForDateAsync(DateOnly date, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<IndicatorGoalsDto>> GetHistoryAsync(CancellationToken cancellationToken = default);
    Task ScheduleAsync(IndicatorGoalsDto goals, string createdBy, CancellationToken cancellationToken = default);
}
