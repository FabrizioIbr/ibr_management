namespace Ibr.Application.Vacations;

/// <summary>
/// Integración Buk → Ledger V2. Permanece desactivada para escrituras reales hasta validar
/// apertura y persistencia. Buk es fuente de solicitudes, no autoridad del saldo.
/// </summary>
public sealed class VacationBukLedgerOptions
{
    public bool Enabled { get; set; }
    public bool DryRun { get; set; } = true;
    public int MaxRequests { get; set; } = 250;
    /// <summary>Corrida de apertura cuyos goces no deben republicarse si Buk no cambió los días.</summary>
    public int? OpeningRunId { get; set; }
}

public interface IVacationBukLedgerPostingService
{
    Task<VacationBukPostingResult> ProcessAsync(int? employeeId = null, CancellationToken cancellationToken = default);
}

public static class VacationBukPostingAction
{
    public const string Disabled = "Disabled";
    public const string DryRun = "DryRun";
    public const string Posted = "Posted";
    public const string Reversed = "Reversed";
    public const string Reserved = "Reserved";
    public const string Review = "Review";
    public const string Skipped = "Skipped";
}

public sealed record VacationBukPostingResult(
    bool Enabled,
    bool DryRun,
    int Evaluated,
    int Posted,
    int Reversed,
    int Reserved,
    int Planned,
    int Review,
    int Skipped,
    IReadOnlyList<VacationBukPostingItem> Items);

public sealed record VacationBukPostingItem(
    int VacationId,
    int EmployeeId,
    string? VinculoLaboralId,
    string Action,
    decimal? Days,
    string? Period,
    IReadOnlyList<VacationAssignedGoceAllocation> Allocations,
    string? Detail);
