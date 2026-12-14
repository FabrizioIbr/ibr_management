using Ibr.Application.Integrations;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Integrations;
using Microsoft.Extensions.Caching.Memory;

namespace Ibr.Tests;

public sealed class CacheRefreshJobTests
{
    [Fact]
    public void EmployeeRefreshInvalidatesOnlyTaggedBalanceCaches()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var signal = new FunctionalCacheRefreshSignal(cache);
        cache.Set("team:employee-10", "stale");
        cache.Set("team:employee-11", "current");
        FunctionalCacheKeyRegistry.Track("team:employee-10", ["employee:10"], _ => { });
        FunctionalCacheKeyRegistry.Track("team:employee-11", ["employee:11"], _ => { });

        signal.NotifyEmployeeChanged(10);

        Assert.False(cache.TryGetValue("team:employee-10", out _));
        Assert.True(cache.TryGetValue("team:employee-11", out _));
        FunctionalCacheKeyRegistry.RemoveAll(cache);
    }

    [Fact]
    public async Task ManualRefreshInvalidatesFunctionalKeysAndRuleCaches()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var definitionCache = new DefinitionCacheStub();
        var policyCache = new PolicyCacheStub();
        var signal = new FunctionalCacheRefreshSignal();
        var notified = false;
        signal.Refreshed += () => notified = true;
        const string key = "test:functional-cache";
        FunctionalCacheKeyRegistry.Track(key);
        cache.Set(key, "stale");
        var job = new CacheRefreshJob(cache, definitionCache, policyCache, signal);

        var result = await job.RunAsync(Context(IntegrationTrigger.Manual), CancellationToken.None);

        Assert.False(cache.TryGetValue(key, out _));
        Assert.True(definitionCache.Invalidated);
        Assert.True(policyCache.Invalidated);
        Assert.True(notified);
        Assert.Equal(1, result.Updated);
    }

    [Fact]
    public async Task RefreshRejectsNonManualTrigger()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var definitionCache = new DefinitionCacheStub();
        var policyCache = new PolicyCacheStub();
        var job = new CacheRefreshJob(cache, definitionCache, policyCache, new FunctionalCacheRefreshSignal());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            job.RunAsync(Context(IntegrationTrigger.Cron), CancellationToken.None));
        Assert.False(definitionCache.Invalidated);
        Assert.False(policyCache.Invalidated);
    }

    private static IntegrationJobContext Context(string trigger) =>
        new(1, 1, "Internal", "cache-refresh", "/cache/refresh", 1, null, TriggerType: trigger);

    private sealed class DefinitionCacheStub : IVacationDefinitionCache
    {
        public bool Invalidated { get; private set; }
        public Task<IReadOnlyDictionary<int, VacationDefinition>> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<int, VacationDefinition>>(new Dictionary<int, VacationDefinition>());
        public void Invalidate() => Invalidated = true;
    }

    private sealed class PolicyCacheStub : IExpiredDaysPolicyService
    {
        public bool Invalidated { get; private set; }
        public ExpiredDaysPolicy GetForMonth(YearMonth month) => ExpiredDaysPolicy.Carry;
        public void Invalidate() => Invalidated = true;
    }
}
