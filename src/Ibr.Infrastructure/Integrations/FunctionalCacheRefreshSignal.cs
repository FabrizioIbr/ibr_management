namespace Ibr.Infrastructure.Integrations;

/// <summary>Notifica a las vistas de esta instancia que deben volver a cargar datos cuando se soliciten.</summary>
public sealed class FunctionalCacheRefreshSignal
{
    private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache? cache;

    public FunctionalCacheRefreshSignal(Microsoft.Extensions.Caching.Memory.IMemoryCache? cache = null) => this.cache = cache;

    public event Action? Refreshed;

    public void NotifyRefreshed()
    {
        if (cache is not null) FunctionalCacheKeyRegistry.RemoveTag("source:vacation-management", cache);
        Refreshed?.Invoke();
    }

    public void NotifyEmployeeChanged(int employeeId)
    {
        if (employeeId <= 0) return;
        if (cache is not null) FunctionalCacheKeyRegistry.RemoveTag($"employee:{employeeId}", cache);
        NotifyRefreshed();
    }
}

internal static class FunctionalCacheKeyRegistry
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<object, byte> Keys = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<object, Action<object>> RemovalCallbacks = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<object, System.Collections.Concurrent.ConcurrentDictionary<string, byte>> Tags = new();

    public static void Track(object key) => Keys.TryAdd(key, 0);

    public static void Track(object key, Action<object> onRemoved)
    {
        Keys.TryAdd(key, 0);
        RemovalCallbacks[key] = onRemoved;
    }

    public static void Track(object key, IEnumerable<string> tags, Action<object> onRemoved)
    {
        Track(key, onRemoved);
        var keyTags = Tags.GetOrAdd(key, static _ => new(StringComparer.Ordinal));
        foreach (var tag in tags.Where(tag => !string.IsNullOrWhiteSpace(tag))) keyTags.TryAdd(tag, 0);
    }

    public static int RemoveTag(string tag, Microsoft.Extensions.Caching.Memory.IMemoryCache cache)
    {
        var removed = 0;
        foreach (var (key, keyTags) in Tags.ToArray())
        {
            if (!keyTags.ContainsKey(tag)) continue;
            cache.Remove(key);
            if (RemovalCallbacks.TryRemove(key, out var onRemoved)) onRemoved(key);
            Tags.TryRemove(key, out _);
            if (Keys.TryRemove(key, out _)) removed++;
        }
        return removed;
    }

    public static int RemoveAll(Microsoft.Extensions.Caching.Memory.IMemoryCache cache)
    {
        var removed = 0;
        foreach (var key in Keys.Keys)
        {
            cache.Remove(key);
            if (RemovalCallbacks.TryRemove(key, out var onRemoved)) onRemoved(key);
            Tags.TryRemove(key, out _);
            if (Keys.TryRemove(key, out _)) removed++;
        }
        return removed;
    }
}
