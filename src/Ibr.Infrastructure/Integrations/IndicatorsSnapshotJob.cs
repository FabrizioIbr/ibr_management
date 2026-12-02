using Ibr.Application.Integrations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;

namespace Ibr.Infrastructure.Integrations;

/// <summary>
/// Job interno del barrido de snapshots de indicadores. No depende de ningún proveedor externo:
/// se registra como una conexión "Internal" y corre con el mismo planificador que Buk.
/// </summary>
internal sealed class IndicatorsSnapshotJob(IIndicatorSnapshotService snapshots) : IIntegrationJob
{
    public const string JobCode = "indicators-snapshot";

    public string Provider => IntegrationProvider.Internal;

    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        var results = await snapshots.CapturePendingAsync(cancellationToken);
        var employees = results.Sum(result => result.Empleados);

        return new IntegrationJobResult(
            Fetched: results.Count,
            Inserted: employees,
            Updated: employees);
    }
}
