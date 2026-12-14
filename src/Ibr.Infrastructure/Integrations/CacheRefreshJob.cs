using Ibr.Application.Integrations;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Microsoft.Extensions.Caching.Memory;

namespace Ibr.Infrastructure.Integrations;

/// <summary>Invalida cachés de lectura locales sin disparar sincronizaciones ni cálculos masivos.</summary>
internal sealed class CacheRefreshJob(
    IMemoryCache cache,
    IVacationDefinitionCache vacationDefinitionCache,
    IExpiredDaysPolicyService expiredDaysPolicyService,
    FunctionalCacheRefreshSignal refreshSignal) : IIntegrationJob
{
    public string Provider => "Internal";
    public string Code => "cache-refresh";

    public Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(context.TriggerType, IntegrationTrigger.Manual, StringComparison.Ordinal))
            throw new InvalidOperationException("La actualización de caché general solo permite ejecución manual.");

        var removed = FunctionalCacheKeyRegistry.RemoveAll(cache);
        vacationDefinitionCache.Invalidate();
        expiredDaysPolicyService.Invalidate();
        refreshSignal.NotifyRefreshed();

        return Task.FromResult(new IntegrationJobResult(
            Updated: removed,
            Notes: $"Se invalidaron {removed} entradas funcionales, definiciones y política mensual; la planificación se recargará al solicitarla."));
    }
}
