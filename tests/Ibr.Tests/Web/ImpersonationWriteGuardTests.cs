using Ibr.Application.Auth;
using Ibr.Web.Auth;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;

namespace Ibr.Tests.Web;

/// <summary>
/// Durante la ventana en que la cookie aún trae claims de suplantación (hasta que el banner
/// refresca), el guard consulta el log y sigue denegando escrituras.
/// </summary>
public sealed class ImpersonationWriteGuardTests
{
    [Fact]
    public async Task Denies_writes_while_claims_remain_even_if_the_log_already_expired()
    {
        var impersonation = new RecordingImpersonationService();
        var guard = new ImpersonationWriteGuard(
            new StaticAuthenticationStateProvider(Principal(impersonating: true)),
            new HttpContextAccessor(),
            impersonation);

        Assert.False(await guard.CanWriteAsync());
        await Assert.ThrowsAsync<ImpersonationWriteDeniedException>(() => guard.EnsureCanWriteAsync());
        Assert.Equal(2, impersonation.ValidateCalls);
    }

    [Fact]
    public async Task Allows_writes_without_impersonation()
    {
        var guard = new ImpersonationWriteGuard(
            new StaticAuthenticationStateProvider(Principal(impersonating: false)),
            new HttpContextAccessor(),
            new RecordingImpersonationService());

        Assert.True(await guard.CanWriteAsync());
    }

    private static ClaimsPrincipal Principal(bool impersonating)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, "1"),
            new(AuthClaims.EmployeeId, "40")
        };

        if (impersonating)
        {
            claims.Add(new Claim(AuthClaims.ImpersonatedEmployeeId, "11"));
            claims.Add(new Claim(AuthClaims.ImpersonationLogId, "7"));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private sealed class StaticAuthenticationStateProvider(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(user));
    }

    private sealed class RecordingImpersonationService : IImpersonationService
    {
        public int ValidateCalls { get; private set; }

        public Task<ImpersonationSessionState> ValidateSessionAsync(
            int adminUserId, int logId, int employeeId, CancellationToken cancellationToken = default)
        {
            ValidateCalls++;
            return Task.FromResult(new ImpersonationSessionState(false, null, 0));
        }

        public Task<ImpersonationStartResult> StartAsync(
            int adminUserId, int employeeId, string? ip = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task EndAsync(int logId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task CloseOpenSessionsAsync(int adminUserId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<ImpersonationRenewResult> RenewAsync(
            int adminUserId, int logId, int employeeId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ImpersonationEmployeeDto>> SearchAsync(
            string term, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
