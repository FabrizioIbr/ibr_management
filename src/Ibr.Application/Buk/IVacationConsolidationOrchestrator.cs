namespace Ibr.Application.Buk;

/// <summary>Coordina la consulta Buk, consolidación y convalidación del ciclo vacacional.</summary>
public interface IVacationConsolidationOrchestrator
{
    Task<VacationConsolidationRunResult> RunAsync(
        int connectionId,
        int? integrationRunId = null,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<int>? employeeIds = null);
}

public sealed class VacationConsolidationOptions
{
    public const string SectionName = "Vacations:Consolidation";
    public int MaxBatchSize { get; set; } = 100;
}

public sealed record VacationConsolidationRunResult(
    int CandidatePeriods,
    int EmployeesQueried,
    int PeriodsClosed,
    int PeriodsValidated,
    int EmployeesFailed);
