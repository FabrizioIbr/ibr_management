using Ibr.Application.Ibri.Contracts;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations.Ibri;

/// <summary>
/// Estado operativo de Vacaciones para Ibri. Consulta solo configuracion y bitacoras existentes,
/// no ejecuta sincronizaciones y no expone errores tecnicos ni datos administrativos.
/// </summary>
public sealed class IbriVacationStatusService(IDbContextFactory<IbrDbContext> dbContextFactory)
    : IIbriVacationStatusService
{
    private static readonly (string Code, string Label)[] Processes =
    [
        ("employees", "Actualización de colaboradores"),
        ("vacations", "Actualización de solicitudes"),
        ("vacation-ledger", "Actualización de saldos vacacionales"),
        ("vacation-consolidation", "Actualización de derechos")
    ];

    public async Task<IbriBukStatusDto> GetBukStatusAsync(CancellationToken cancellationToken = default)
    {
        var codes = Processes.Select(process => process.Code).ToArray();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var endpoints = await db.IntegrationEndpoints.AsNoTracking()
            .Where(endpoint => codes.Contains(endpoint.Code))
            .Select(endpoint => new { endpoint.EndpointId, endpoint.Code, endpoint.CronExpression, endpoint.TimeZoneId })
            .ToListAsync(cancellationToken);

        var result = new List<IbriBukProcessStatusDto>(endpoints.Count);
        foreach (var defined in Processes)
        {
            var endpoint = endpoints.FirstOrDefault(row =>
                string.Equals(row.Code, defined.Code, StringComparison.OrdinalIgnoreCase));
            if (endpoint is null) continue;

            var runs = await db.IntegrationRuns.AsNoTracking()
                .Where(run => run.EndpointId == endpoint.EndpointId)
                .OrderByDescending(run => run.StartedAt)
                .Take(100)
                .Select(run => new { run.Status, run.StartedAt, run.FinishedAt })
                .ToListAsync(cancellationToken);

            var lastSuccess = runs.FirstOrDefault(run => run.Status == IntegrationRunStatus.Success);
            var lastAttempt = runs.FirstOrDefault();
            result.Add(new IbriBukProcessStatusDto(
                endpoint.Code,
                defined.Label,
                endpoint.CronExpression,
                endpoint.TimeZoneId,
                runs.Any(run => run.Status == IntegrationRunStatus.Running),
                lastSuccess?.FinishedAt ?? lastSuccess?.StartedAt,
                string.Equals(lastAttempt?.Status, IntegrationRunStatus.Failed, StringComparison.Ordinal),
                string.Equals(lastAttempt?.Status, IntegrationRunStatus.PartialSuccess, StringComparison.Ordinal)));
        }

        return new IbriBukStatusDto(result);
    }

    public async Task<IReadOnlyList<IbriPolicySnapshotDto>> GetPolicyHistoryAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.IndicatorPolicies.AsNoTracking()
            .OrderBy(row => row.EffectiveFrom)
            .Select(row => new { row.Policy, row.EffectiveFrom, row.Note })
            .ToListAsync(cancellationToken);

        return rows.Select(row => new IbriPolicySnapshotDto(
                string.Equals(row.Policy, IndicatorPolicyCode.Freeze, StringComparison.OrdinalIgnoreCase)
                    ? IndicatorPolicyCode.Freeze
                    : IndicatorPolicyCode.Carry,
                string.Equals(row.Policy, IndicatorPolicyCode.Freeze, StringComparison.OrdinalIgnoreCase)
                    ? "Freeze"
                    : "Carry",
                row.EffectiveFrom,
                row.Note))
            .ToList();
    }
}
