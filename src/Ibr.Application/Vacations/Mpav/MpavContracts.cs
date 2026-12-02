using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations.Mpav;

/// <summary>Error de dominio MPAV (no de validación de formulario).</summary>
public sealed class MpavDomainException(string code, string message, string? detail = null)
    : Exception(message)
{
    public string Code { get; } = code;
    public string? Detail { get; } = detail;
}

public sealed record MpavBlockView(
    int Id,
    int Order,
    int DaysCents,
    string State,
    bool IncludesDecimal,
    bool Mandatory,
    DateOnly StartDate,
    DateOnly EndDate);

public sealed record MpavPeriodView(
    int Id,
    int EmployeeId,
    string PeriodLabel,
    int TotalCents,
    int UsedCents,
    int ReservedCents,
    int AccruedTodayCents,
    int AdvanceCents,
    bool DecimalConsumed,
    int DecimalCents,
    DateOnly MaxGoceDate,
    string Mode,
    IReadOnlyList<MpavBlockView> Blocks);

public sealed record MpavCancelResult(MpavPeriodView Period, int CancelledBlockId, int CancelledDaysCents);

public sealed record MpavDriftResult(
    bool HasDrift,
    int StoredTotalCents,
    int CurrentTotalCents,
    string? StoredHash,
    string ExpectedHash);

public interface IMpavService
{
    Task<MpavPeriodView?> GetPeriodAsync(int periodId, CancellationToken cancellationToken = default);
    Task<MpavPeriodView> PlanPeriodAsync(int periodId, DateOnly start, string actor, string reason, CancellationToken cancellationToken = default);
    Task<MpavBlockView> CreateBlockAsync(int periodId, int daysCents, DateOnly start, DateOnly end, bool mandatory, string actor, string reason, CancellationToken cancellationToken = default);
    Task<MpavCancelResult> CancelBlockAsync(int blockId, int? cancelDaysCents, string actor, string reason, CancellationToken cancellationToken = default);
    Task<MpavPeriodView> ReplanAsync(int periodId, string actor, string reason, CancellationToken cancellationToken = default);
    Task<MpavBlockView> TransitionAsync(int blockId, string targetState, string actor, CancellationToken cancellationToken = default);
    Task<MpavParameters> GetParametersAsync(CancellationToken cancellationToken = default);
    Task<MpavParameters> SaveParametersAsync(MpavParameters parameters, CancellationToken cancellationToken = default);
    Task<MpavDriftResult> CheckTDriftAsync(int periodId, int currentTotalCents, DateTime c4CalculatedAt, string actor, CancellationToken cancellationToken = default);
}
