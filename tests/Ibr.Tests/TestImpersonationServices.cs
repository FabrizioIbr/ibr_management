using Ibr.Application.Auth;

namespace Ibr.Tests;

internal sealed class AllowAllWriteGuard : IImpersonationWriteGuard
{
    public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

internal sealed class DenyWriteGuard : IImpersonationWriteGuard
{
    public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

    public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default) =>
        throw new ImpersonationWriteDeniedException();
}

internal sealed class AllowHistoricalWriteGuard : IRemuneracionesHistoricalWriteGuard
{
    public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

internal sealed class DenyHistoricalWriteGuard : IRemuneracionesHistoricalWriteGuard
{
    public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default) =>
        throw new UnauthorizedAccessException("Rol insuficiente.");
}

internal sealed class StubImpersonationService(bool active) : IImpersonationService
{
    public Task<ImpersonationStartResult> StartAsync(
        int adminUserId, int employeeId, string? ip = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task EndAsync(int logId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task CloseOpenSessionsAsync(int adminUserId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<ImpersonationSessionState> ValidateSessionAsync(
        int adminUserId, int logId, int employeeId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ImpersonationSessionState(
            active, active ? DateTime.UtcNow.AddMinutes(30) : null, 0));

    public Task<ImpersonationRenewResult> RenewAsync(
        int adminUserId, int logId, int employeeId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<ImpersonationEmployeeDto>> SearchAsync(
        string term, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
