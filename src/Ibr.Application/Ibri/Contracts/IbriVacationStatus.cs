namespace Ibr.Application.Ibri.Contracts;

/// <summary>Estado de un proceso de actualizacion con Buk, ya saneado para el aprobador.</summary>
public sealed record IbriBukProcessStatusDto(
    string Code,
    string Label,
    string? CronExpression,
    string TimeZoneId,
    bool IsRunning,
    DateTime? LastSuccessAtUtc,
    bool LastAttemptFailed,
    bool LastAttemptPartial);

/// <summary>Resumen de solo lectura del estado de actualizacion con Buk.</summary>
public sealed record IbriBukStatusDto(
    IReadOnlyList<IbriBukProcessStatusDto> Processes)
{
    public bool HasConfiguration => Processes.Count > 0;

    public bool AnyRunning => Processes.Any(process => process.IsRunning);

    public bool HasActiveFailure => Processes.Any(process => process.LastAttemptFailed);

    public bool LastUpdatePartial => Processes.Any(process => process.LastAttemptPartial);
}

/// <summary>Vigencia historica de la politica de dias vencidos (Carry/Freeze).</summary>
public sealed record IbriPolicySnapshotDto(
    string Code,
    string Label,
    DateOnly EffectiveFrom,
    string? Note);

/// <summary>Consultas de solo lectura que Ibri usa para explicar el estado operativo de Vacaciones.</summary>
public interface IIbriVacationStatusService
{
    Task<IbriBukStatusDto> GetBukStatusAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IbriPolicySnapshotDto>> GetPolicyHistoryAsync(CancellationToken cancellationToken = default);
}
