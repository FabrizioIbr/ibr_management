using Ibr.Application.Buk;
using Ibr.Application.Integrations;
using Ibr.Domain.Entities;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Buk;

/// <summary>Job de integraciones para consolidar y convalidar derechos vacacionales Buk.</summary>
internal sealed class BukVacationConsolidationJob(
    IVacationConsolidationOrchestrator orchestrator,
    IOptions<VacationConsolidationOptions> options) : IIntegrationJob
{
    public const string JobCode = "vacation-consolidation";

    public string Provider => IntegrationProvider.Buk;
    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(
        IntegrationJobContext context,
        CancellationToken cancellationToken)
    {
        var selectedIds = ResolveEmployeeIds(context);
        var result = await orchestrator.RunAsync(
            context.ConnectionId,
            context.IntegrationRunId,
            cancellationToken,
            selectedIds);

        var successfulEmployees = Math.Max(0, result.EmployeesQueried - result.EmployeesFailed);
        var unchanged = Math.Max(0, successfulEmployees - result.PeriodsClosed - result.PeriodsValidated);
        var notes = $"Candidatos={result.CandidatePeriods}; colaboradores consultados={result.EmployeesQueried}; " +
                    $"cierres={result.PeriodsClosed}; convalidados={result.PeriodsValidated}; " +
                    $"colaboradores fallidos={result.EmployeesFailed}.";
        return new IntegrationJobResult(
            Fetched: result.CandidatePeriods,
            Inserted: result.PeriodsClosed,
            Updated: result.PeriodsValidated,
            Unchanged: unchanged,
            Failed: result.EmployeesFailed,
            Notes: notes);
    }

    private IReadOnlyCollection<int>? ResolveEmployeeIds(IntegrationJobContext context)
    {
        var hasSingle = context.EmployeeId.HasValue;
        var hasMany = context.EmployeeIds is not null;
        if (hasSingle && hasMany)
            throw new InvalidOperationException("Indica EmployeeID o EmployeeIDs, no ambos.");

        if (context.TriggerType == IntegrationTrigger.Manual)
        {
            if (!hasSingle && !hasMany)
                throw new InvalidOperationException("La ejecución manual requiere EmployeeID o una lista EmployeeIDs.");
            if (hasMany && context.EmployeeIds!.Count == 0)
                throw new InvalidOperationException("EmployeeIDs no puede estar vacío en una ejecución manual.");
        }
        else if (context.TriggerType == IntegrationTrigger.Cron)
        {
            if (hasSingle || hasMany)
                throw new InvalidOperationException("La ejecución automática selecciona candidatos locales y no admite IDs manuales.");
            return null;
        }
        else
        {
            throw new InvalidOperationException("La consolidación vacacional solo admite ejecución manual o Cron.");
        }

        var ids = hasSingle ? [context.EmployeeId!.Value] : context.EmployeeIds!.ToArray();
        if (ids.Any(id => id <= 0))
            throw new InvalidOperationException("Todos los EmployeeID deben ser enteros mayores que cero.");
        ids = ids.Distinct().Order().ToArray();
        if (options.Value.MaxBatchSize <= 0)
            throw new InvalidOperationException("Vacations:Consolidation:MaxBatchSize debe ser mayor que cero.");
        if (ids.Length > options.Value.MaxBatchSize)
            throw new InvalidOperationException(
                $"La ejecución manual supera el máximo configurado de {options.Value.MaxBatchSize} EmployeeIDs.");
        return ids;
    }
}
