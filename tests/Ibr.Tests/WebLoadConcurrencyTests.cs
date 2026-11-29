using System.Net;
using Ibr.Infrastructure.Persistence;
using Ibr.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ibr.Tests;

/// <summary>
/// Carga HTTP: 20 requests simultáneas contra /health atravesando la pipeline real
/// (WebApplicationFactory). El contexto Scoped de cada request se resuelve ahora desde la
/// fábrica (un contexto por request); el proveedor SQL Server se sustituye por SQLite para
/// poder probar sin instancia, y se retira el AuthorizeFilter global solo en este entorno de prueba.
/// </summary>
public sealed class WebLoadConcurrencyTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(AppContext.BaseDirectory, $"ibr-load-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _factory;

    public WebLoadConcurrencyTests()
    {
        var connectionString = $"Data Source={_databasePath}";
        using (var db = new IbrDbContext(new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connectionString).Options))
        {
            db.Database.EnsureCreated();
        }

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    // AddInfrastructure solo necesita una cadena SQL válida: el provider real
                    // se reemplaza por SQLite en ConfigureTestServices.
                    ["ConnectionStrings:Default"] = "Server=localhost;Database=ibr-load-test;Trusted_Connection=True;TrustServerCertificate=True;",
                    ["Auth:EntraId:TenantId"] = "tenant-de-prueba",
                    ["Auth:EntraId:ClientId"] = "client-de-prueba",
                    ["Auth:EntraId:ClientSecret"] = "secret-de-prueba",
                }));

            builder.ConfigureTestServices(services =>
            {
                // Quitar TODAS las registrations del proveedor SQL Server: en EF Core 9+ la acción
                // de options vive en IDbContextOptionsConfiguration<T>, no solo en DbContextOptions<T>.
                var stale = services.Where(descriptor =>
                    descriptor.ServiceType == typeof(DbContextOptions<IbrDbContext>)
                    || descriptor.ServiceType == typeof(DbContextOptions)
                    || descriptor.ServiceType == typeof(IDbContextFactory<IbrDbContext>)
                    || descriptor.ServiceType == typeof(IbrDbContext)
                    || descriptor.ServiceType.Name.StartsWith("IDbContextOptionsConfiguration", StringComparison.Ordinal)).ToList();
                foreach (var descriptor in stale) services.Remove(descriptor);

                services.AddDbContextFactory<IbrDbContext>(options => options.UseSqlite(connectionString));
                services.AddScoped(provider => provider.GetRequiredService<IDbContextFactory<IbrDbContext>>().CreateDbContext());
                services.AddScoped<Ibr.Application.Auth.IImpersonationWriteGuard, AllowAllWriteGuard>();

                // El filtro global exige sesión; la sonda de carga no navega el login Entra.
                services.Configure<MvcOptions>(options => options.Filters.Clear());
            });
        });
    }

    [Fact]
    public async Task Blazor_hub_is_anonymous_but_pages_keep_the_deny_by_default_policy()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Regresión del bug: el FallbackPolicy interceptaba /_blazor/negotiate, blazor.web.js
        // recibía el HTML del login y fallaba con "JSON.parse: unexpected character"; el circuito
        // no arrancaba y el botón "Iniciar sesión con Microsoft" no hacía nada.
        var negotiate = await client.PostAsync("/_blazor/negotiate?negotiateVersion=1", null);
        Assert.Equal(HttpStatusCode.OK, negotiate.StatusCode);
        Assert.Contains("negotiateVersion", await negotiate.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var initializers = await client.GetAsync("/_blazor/initializers");
        Assert.Equal(HttpStatusCode.OK, initializers.StatusCode);

        // Un prefijo parecido no debe heredar el AllowAnonymous del hub: con un cliente anónimo
        // recibe el reto normal de autenticación (o 404 si ya hay sesión), nunca un negotiate.
        var lookalike = await client.GetAsync("/_blazorfake");
        Assert.NotEqual(HttpStatusCode.OK, lookalike.StatusCode);
        Assert.DoesNotContain("negotiateVersion", await lookalike.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        if (lookalike.Headers.Location is { } location)
        {
            Assert.Contains("/login", location.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("/ruta-que-no-existe")]
    [InlineData("/_blazorfake")]
    public async Task Unknown_paths_for_anonymous_redirect_to_login(string path)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Decisión explícita: las rutas desconocidas siguen protegidas por el FallbackPolicy.
        // NotFound es una página @page "/not-found" (no el fallback HTTP), así que su
        // [AllowAnonymous] no abre el espacio de rutas desconocidas.
        var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/login", response.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NotFound_route_is_anonymous()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Ruta directa /not-found (también usada por UseStatusCodePagesWithReExecute para
        // usuarios autenticados). No convierte el fallback de rutas desconocidas en público.
        var response = await client.GetAsync("/not-found");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Protected_page_still_redirects_to_login_after_hub_fix()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var dashboard = await client.GetAsync("/dashboard");
        Assert.Equal(HttpStatusCode.Redirect, dashboard.StatusCode);
        Assert.Contains("/login", dashboard.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Every_blazor_hub_endpoint_is_marked_anonymous()
    {
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>();
        var hubEndpoints = endpoints.Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText is { } raw && BlazorEndpointExtensions.IsBlazorHubPath(raw))
            .ToList();

        Assert.NotEmpty(hubEndpoints);
        Assert.All(hubEndpoints, endpoint =>
            Assert.Contains(endpoint.Metadata, metadata => metadata is IAllowAnonymous));
    }

    [Fact]
    public async Task Blazor_hub_upgrade_is_not_redirected_to_login()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var request = new HttpRequestMessage(HttpMethod.Get, "/_blazor");
        request.Headers.Connection.Add("Upgrade");
        request.Headers.Upgrade.Add(new System.Net.Http.Headers.ProductHeaderValue("websocket"));

        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        // El TestServer no completa un handshake real, pero si el hub no fuera anónimo
        // la respuesta sería un 302 hacia /login antes de llegar al hub.
        Assert.NotEqual(HttpStatusCode.Redirect, response.StatusCode);
        if (response.Headers.Location is { } location)
        {
            Assert.DoesNotContain("/login", location.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task TwentyConcurrentRequests_AlwaysOk_AndNoSharedContext()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => client.GetAsync("/health")));

        var bodies = await Task.WhenAll(responses.Select(response => response.Content.ReadAsStringAsync()));
        Assert.True(
            responses.All(response => response.StatusCode == HttpStatusCode.OK),
            $"status={responses[0].StatusCode} body={bodies[0]}");
        Assert.All(bodies, body => Assert.Contains("ok", body, StringComparison.Ordinal));
    }

    public void Dispose()
    {
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        if (File.Exists(_databasePath)) File.Delete(_databasePath);
    }
}
