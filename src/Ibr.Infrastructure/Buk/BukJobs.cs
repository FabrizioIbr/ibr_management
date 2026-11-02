using Ibr.Application.Buk;
using Ibr.Application.Integrations;
using Ibr.Domain.Entities;

namespace Ibr.Infrastructure.Buk;

/// <summary>Job del endpoint <c>employees</c> de Buk: áreas, cargos, empleados y usuarios nuevos.</summary>
internal sealed class BukEmployeesJob(IBukSyncService sync) : IIntegrationJob
{
    public const string JobCode = "employees";

    public string Provider => IntegrationProvider.Buk;

    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        var result = await sync.SyncAsync(context.ConnectionId, cancellationToken);

        // Inserted/Updated granular queda pendiente: llegará cuando el upsert use Empleados.SourceHash.
        return new IntegrationJobResult(
            Fetched: result.Areas + result.Cargos + result.EmployeesRead,
            Inserted: result.NewUsers,
            Updated: result.EmployeesSaved);
    }
}

/// <summary>Job del endpoint <c>vacations</c> de Buk: periodos y solicitudes de vacaciones.</summary>
internal sealed class BukVacationsJob(IVacationSyncService sync) : IIntegrationJob
{
    public const string JobCode = "vacations";

    public string Provider => IntegrationProvider.Buk;

    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        var result = await sync.SyncAsync(context.ConnectionId, cancellationToken);

        return new IntegrationJobResult(
            Fetched: result.Periods + result.Requests,
            Updated: result.Periods + result.Requests);
    }
}
