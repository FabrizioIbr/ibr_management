using Ibr.Application.Auth;
using Ibr.Web.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Ibr.Tests.Web;

public sealed class ConfiguredCookieEventsTests
{
    private static ConfiguredCookieEvents CreateEvents() => new(
        Options.Create(new SecurityOptions()),
        new AlwaysValidSessionValidator(),
        new MemoryCache(new MemoryCacheOptions()),
        TimeProvider.System);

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
}
