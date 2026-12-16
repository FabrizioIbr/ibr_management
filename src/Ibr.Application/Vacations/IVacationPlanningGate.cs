namespace Ibr.Application.Vacations;

/// <summary>Coordina escrituras de planificación con la sincronización de vacaciones (endpoint 3).</summary>
public interface IVacationPlanningGate
{
    Task<IAsyncDisposable> EnterPlanningWriteAsync(CancellationToken cancellationToken = default);
    Task<IAsyncDisposable?> TryEnterPlanningReconciliationAsync(CancellationToken cancellationToken = default);
    Task<IAsyncDisposable> EnterVacationSyncAsync(int endpointId, CancellationToken cancellationToken = default);
    Task<IAsyncDisposable?> TryEnterIndicatorsDependencyAsync(CancellationToken cancellationToken = default);
    Task<IAsyncDisposable?> TryEnterIndicatorsCaptureAsync(CancellationToken cancellationToken = default);
    Task<bool> IsVacationSyncRunningAsync(CancellationToken cancellationToken = default);
}

public sealed class VacationPlanningSyncRunningException()
    : InvalidOperationException("La actualización de vacaciones está en progreso. Podrás continuar con tu planificación cuando finalice.");

public sealed class NoopAsyncDisposable : IAsyncDisposable
{
    public static NoopAsyncDisposable Instance { get; } = new();
    private NoopAsyncDisposable() { }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
