using Ibr.Application.Auth;
using Ibr.Web.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace Ibr.Tests.Web;

public sealed class ConfiguredCookieEventsTests
{
    private static ConfiguredCookieEvents CreateEvents() => new(
        Options.Create(new SecurityOptions()),
        new AlwaysValidSessionValidator(),
        new NoImpersonation(),
        new MemoryCache(new MemoryCacheOptions()),
        TimeProvider.System);

    [Fact]
    public async Task Expired_impersonation_is_removed_from_the_principal_and_the_cookie()
    {
        var auth = new RecordingAuthenticationService();
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection()
                .AddSingleton<IAuthenticationService>(auth)
                .BuildServiceProvider()
        };

        var scheme = new AuthenticationScheme(
            CookieAuthenticationDefaults.AuthenticationScheme, null, typeof(CookieAuthenticationHandler));

        var identity = new ClaimsIdentity(
        [
            new(ClaimTypes.NameIdentifier, "1"),
            new(AuthClaims.EmployeeId, "10"),
            new(AuthClaims.ImpersonatedEmployeeId, "20"),
            new(AuthClaims.ImpersonatedName, "Suplantado"),
            new(AuthClaims.ImpersonationLogId, "7"),
            new(AuthClaims.ImpersonationExpiresAt, DateTime.UtcNow.AddMinutes(-1).ToString("O"))
        ], CookieAuthenticationDefaults.AuthenticationScheme);

        var ticket = new AuthenticationTicket(
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow },
            CookieAuthenticationDefaults.AuthenticationScheme);

        var context = new CookieValidatePrincipalContext(
            http, scheme, new CookieAuthenticationOptions(), ticket);

        await CreateEvents().ValidatePrincipal(context);

        Assert.False(context.Principal!.IsImpersonating());
        Assert.NotNull(auth.SignedInPrincipal);
        Assert.False(auth.SignedInPrincipal!.IsImpersonating());
    }

    private static RedirectContext<CookieAuthenticationOptions> Context(string path)
    {
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        var scheme = new AuthenticationScheme("cookie", null, typeof(CookieAuthenticationHandler));
        return new RedirectContext<CookieAuthenticationOptions>(
            http, scheme, new CookieAuthenticationOptions(), new AuthenticationProperties(), "/login");
    }

    [Fact]
    public async Task Api_login_redirect_becomes_401_without_location()
    {
        var context = Context("/api/users");

        await CreateEvents().RedirectToLogin(context);

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.False(context.Response.Headers.ContainsKey("Location"));
    }

    [Fact]
    public async Task Api_access_denied_becomes_403_without_location()
    {
        var context = Context("/api/remuneraciones/empleados");

        await CreateEvents().RedirectToAccessDenied(context);

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.False(context.Response.Headers.ContainsKey("Location"));
    }

    [Fact]
    public async Task Non_api_keeps_the_redirect()
    {
        var login = Context("/dashboard");
        var denied = Context("/dashboard");

        await CreateEvents().RedirectToLogin(login);
        await CreateEvents().RedirectToAccessDenied(denied);

        Assert.Equal("/login", login.Response.Headers.Location.ToString());
        Assert.Equal("/login", denied.Response.Headers.Location.ToString());
    }

    private sealed class AlwaysValidSessionValidator : IUserSessionValidator
    {
        public Task<bool> IsValidAsync(int userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class RecordingAuthenticationService : IAuthenticationService
    {
        public ClaimsPrincipal? SignedInPrincipal { get; private set; }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties)
        {
            SignedInPrincipal = principal;
            return Task.CompletedTask;
        }

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;
    }

    private sealed class NoImpersonation : IImpersonationService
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
            Task.FromResult(new ImpersonationSessionState(false, null, 0));

        public Task<ImpersonationRenewResult> RenewAsync(
            int adminUserId, int logId, int employeeId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ImpersonationEmployeeDto>> SearchAsync(
            string term, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
