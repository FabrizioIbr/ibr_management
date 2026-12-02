namespace Ibr.Web.Services;

/// <summary>
/// Estado operativo del planificador en la instancia actual y señal de invalidación para recargar
/// la configuración sin consultar SQL cada minuto. El estado es en memoria porque el planificador
/// y la UI comparten proceso; el heartbeat persistido representa "última actividad", no liveness.
/// </summary>
internal sealed class IntegrationSchedulerRuntime
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _signal = new(0, 1);

    private bool _isRunning;
    private bool _loaded;
    private string _instanceId = string.Empty;
    private DateTime _startedAt;
    private DateTime? _lastCheckAt;
    private DateTime? _lastJobAt;
    private DateTime? _nextDueAt;
    private int _scheduledCount;
    private string? _lastError;
    private DateTime? _lastErrorAt;

    public void MarkStarted(string instanceId, DateTime now)
    {
        lock (_gate)
        {
            _isRunning = true;
            _loaded = false;
            _instanceId = instanceId;
            _startedAt = now;
            _lastCheckAt = null;
            _lastError = null;
            _lastErrorAt = null;
        }
    }

    public void MarkLoaded(int scheduledCount, DateTime? nextDueAt, DateTime now)
    {
        lock (_gate)
        {
            _loaded = true;
            _scheduledCount = scheduledCount;
            _nextDueAt = nextDueAt;
            _lastCheckAt = now;
        }
    }

    public void MarkCheck(int scheduledCount, DateTime? nextDueAt, DateTime now)
    {
        lock (_gate)
        {
            _scheduledCount = scheduledCount;
            _nextDueAt = nextDueAt;
            _lastCheckAt = now;
        }
    }

    public void MarkJob(DateTime now)
    {
        lock (_gate)
        {
            _lastJobAt = now;
        }
    }

    public void MarkError(string message, DateTime now)
    {
        lock (_gate)
        {
            _lastError = message;
            _lastErrorAt = now;
        }
    }

    public void MarkStopped()
    {
        lock (_gate)
        {
            _isRunning = false;
            _loaded = false;
        }
    }

    public SchedulerRuntimeSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return new SchedulerRuntimeSnapshot(
                _isRunning,
                _loaded,
                _instanceId,
                _startedAt,
                _lastCheckAt,
                _lastJobAt,
                _nextDueAt,
                _scheduledCount,
                _lastError,
                _lastErrorAt);
        }
    }

    /// <summary>Despierta al planificador para que recargue la configuración desde SQL.</summary>
    public void NotifyConfigurationChanged()
    {
        lock (_gate)
        {
            if (_signal.CurrentCount == 0)
            {
                try
                {
                    _signal.Release();
                }
                catch (SemaphoreFullException)
                {
                    // Otra notificación ya está pendiente; se coalescen.
                }
            }
        }
    }

    /// <summary>
    /// Espera la señal o el vencimiento del próximo trabajo. Devuelve true si hubo señal.
    /// <paramref name="delay"/> null espera indefinidamente hasta una señal o cancelación.
    /// </summary>
    public async Task<bool> WaitForSignalAsync(TimeSpan? delay, CancellationToken cancellationToken)
    {
        if (delay is { } finite && finite <= TimeSpan.Zero) return false;
        if (delay is null)
        {
            await _signal.WaitAsync(cancellationToken);
            return true;
        }

        return await _signal.WaitAsync(delay.Value, cancellationToken);
    }
}

internal sealed record SchedulerRuntimeSnapshot(
    bool IsRunning,
    bool Loaded,
    string InstanceId,
    DateTime StartedAt,
    DateTime? LastCheckAt,
    DateTime? LastJobAt,
    DateTime? NextDueAt,
    int ScheduledCount,
    string? LastError,
    DateTime? LastErrorAt);
