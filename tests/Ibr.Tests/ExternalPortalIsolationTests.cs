using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Ibr.Tests;

public sealed class ExternalPortalIsolationTests : IClassFixture<ExternalPortalFactory>
{
    private readonly ExternalPortalFactory _factory;

    public ExternalPortalIsolationTests(ExternalPortalFactory factory) => _factory = factory;

    [Theory]
    [InlineData("/externo/ceses")]
    [InlineData("/externo/ceses/acceso")]
    [InlineData("/externo/ceses/verificacion")]
    [InlineData("/externo/ceses/seguimiento")]
    [InlineData("/externo/ceses/informacion-no-disponible")]
    public async Task Public_external_routes_do_not_challenge_entra(string path)
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("login.microsoftonline.com", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("portal-sidebar", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/ceses/expedientes", html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/ceses/expedientes")]
    [InlineData("/ceses/configuracion")]
    [InlineData("/ceses/auditoria")]
    [InlineData("/ceses/liquidaciones")]
    public async Task Internal_route_still_requires_authentication(string path)
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var response = await client.GetAsync(path);

        Assert.True(response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
    }
}

public sealed class ExternalPortalFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:EntraId:TenantId"] = "00000000-0000-0000-0000-000000000000",
            ["Auth:EntraId:ClientId"] = "00000000-0000-0000-0000-000000000000",
            ["Auth:EntraId:ClientSecret"] = "test-only",
            ["ConnectionStrings:Default"] = "Server=(localdb)\\MSSQLLocalDB;Database=IbrExternalTest;Trusted_Connection=True;"
        }));
        builder.ConfigureServices(services => services.RemoveAll<IHostedService>());
    }
}
