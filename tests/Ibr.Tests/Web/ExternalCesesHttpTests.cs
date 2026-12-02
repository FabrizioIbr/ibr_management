using System.Net;
using System.Text.RegularExpressions;
using Ibr.Application.External.Ceses;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Ibr.Tests.Web;

public sealed class ExternalCesesHttpTests : IAsyncLifetime
{
    private IbrWebApplicationFactory _factory = null!;
    private HttpClient _client = null!;
    private string _token = string.Empty;

    public async Task InitializeAsync()
    {
        _factory = new IbrWebApplicationFactory(replaceAuthentication: false);
        await _factory.SeedAsync(db =>
        {
            db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            db.Employees.Add(new Employee
            {
                EmployeeId = 100,
                CompanyId = 2,
                DocumentType = "dni",
                DocumentNumber = "12345678",
                FullName = "Extrabajador Prueba",
                Email = "personal@example.test",
                HireDate = new DateOnly(2024, 1, 1),
                FechaCese = new DateOnly(2025, 1, 1),
                Status = "inactivo"
            });
            db.CesadoProcesos.Add(new CesadoProceso
            {
                CesadoProcesoID = 1,
                EmployeeID = 100,
                CompanyID = 2,
                SeguimientoActivo = true,
                EstadoGeneral = "EnVerificacion",
                EstadoVerificacionActivos = CesadoProcesoEstado.SinVerificar,
                Periodo = "ENERO",
                FechaIngreso = new DateOnly(2024, 1, 1),
                FechaCese = new DateOnly(2025, 1, 1),
                Origen = "Manual"
            });
            return Task.CompletedTask;
        });

        _client = _factory.CreateApiClient();
        using var scope = _factory.Services.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IExternalCesesAccessService>();
        var issued = await access.GenerateAsync(1, "personal@example.test", "test-http");
        _token = Uri.UnescapeDataString(issued.Link.Split("t=", 2)[1]);
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Otp_valido_completa_flujo_y_logout()
    {
        var verification = await _client.GetAsync(VerificationPath());
        verification.EnsureSuccessStatusCode();
        var html = await verification.Content.ReadAsStringAsync();
        Assert.Contains("/externo/ceses/auth/verificar", html);
        Assert.Contains("/externo/ceses/auth/reenviar", html);

        var request = await PostAuthAsync("solicitar", await AntiforgeryAsync(AccessPath()), new() { ["token"] = _token });
        Assert.Equal(HttpStatusCode.Redirect, request.StatusCode);
        Assert.StartsWith("/externo/ceses/verificacion?t=", request.Headers.Location!.OriginalString);

        var code = LastCode();
        var verify = await PostAuthAsync("verificar", await AntiforgeryAsync(VerificationPath()), new()
        {
            ["token"] = _token,
            ["code"] = code
        });
        Assert.Equal(HttpStatusCode.Redirect, verify.StatusCode);
        Assert.Equal("/externo/ceses/seguimiento", verify.Headers.Location!.OriginalString);

        var follow = await _client.GetAsync("/externo/ceses/seguimiento");
        Assert.Equal(HttpStatusCode.OK, follow.StatusCode);
        var followHtml = await follow.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Necesitas un enlace de acceso válido", followHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Hola, Extrabajador", followHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Consulta el avance de tu proceso de cese", followHtml, StringComparison.OrdinalIgnoreCase);
        // El seguimiento externo es SSR estático: no debe abrir un circuito interactivo que
        // reconectaría por /_blazor sin la cookie limitada a /externo.
        Assert.DoesNotContain("\"type\":\"server\"", followHtml, StringComparison.Ordinal);
        Assert.Contains("/externo/ceses/auth/salir", followHtml, StringComparison.Ordinal);
        Assert.Contains("Avance del proceso", followHtml, StringComparison.Ordinal);

        var logout = await PostAuthAsync("salir", await AntiforgeryAsync("/externo/ceses/seguimiento"), new());
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Equal("/externo/ceses", logout.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Otp_incorrecto_redirige_con_codigo_de_error()
    {
        await PostAuthAsync("solicitar", await AntiforgeryAsync(AccessPath()), new() { ["token"] = _token });
        var code = LastCode();
        var wrong = code == "000000" ? "111111" : "000000";

        var response = await PostAuthAsync("verificar", await AntiforgeryAsync(VerificationPath()), new()
        {
            ["token"] = _token,
            ["code"] = wrong
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("e=invalid_code", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Otp_expirado_redirige_con_codigo_de_error()
    {
        await PostAuthAsync("solicitar", await AntiforgeryAsync(AccessPath()), new() { ["token"] = _token });
        var code = LastCode();

        using (var scope = _factory.Services.CreateScope())
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<IbrDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            var access = await db.PortalExternoAccesos.SingleAsync();
            access.CodigoExpiraEl = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        var response = await PostAuthAsync("verificar", await AntiforgeryAsync(VerificationPath()), new()
        {
            ["token"] = _token,
            ["code"] = code
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("e=otp_expired", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Reenvio_respeta_espera_y_genera_nuevo_codigo()
    {
        var first = await PostAuthAsync("solicitar", await AntiforgeryAsync(AccessPath()), new() { ["token"] = _token });
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Single(_factory.Mail.Sent);

        var wait = await PostAuthAsync("reenviar", await AntiforgeryAsync(VerificationPath()), new() { ["token"] = _token });
        Assert.Equal(HttpStatusCode.Redirect, wait.StatusCode);
        Assert.Contains("e=otp_wait", wait.Headers.Location!.OriginalString);
        Assert.Single(_factory.Mail.Sent);

        using (var scope = _factory.Services.CreateScope())
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<IbrDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            var access = await db.PortalExternoAccesos.SingleAsync();
            access.CodigoEnviadoEl = DateTime.UtcNow.AddSeconds(-61);
            await db.SaveChangesAsync();
        }

        var resent = await PostAuthAsync("reenviar", await AntiforgeryAsync(VerificationPath()), new() { ["token"] = _token });
        Assert.Equal(HttpStatusCode.Redirect, resent.StatusCode);
        Assert.Contains("r=1", resent.Headers.Location!.OriginalString);
        Assert.Equal(2, _factory.Mail.Sent.Count);

        var code = LastCode();
        var verify = await PostAuthAsync("verificar", await AntiforgeryAsync(VerificationPath()), new()
        {
            ["token"] = _token,
            ["code"] = code
        });
        Assert.Equal(HttpStatusCode.Redirect, verify.StatusCode);
        Assert.Equal("/externo/ceses/seguimiento", verify.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Pagina_de_verificacion_no_acepta_post()
    {
        var response = await _client.PostAsync(
            "/externo/ceses/verificacion",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = _token, ["code"] = "000000" }));

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound);
        Assert.Null(response.Headers.Location);
    }

    private async Task<HttpResponseMessage> PostAuthAsync(string action, string? antiforgery, Dictionary<string, string> fields)
    {
        if (!string.IsNullOrWhiteSpace(antiforgery))
        {
            fields["__RequestVerificationToken"] = antiforgery;
        }

        return await _client.PostAsync($"/externo/ceses/auth/{action}", new FormUrlEncodedContent(fields));
    }

    private async Task<string?> AntiforgeryAsync(string path)
    {
        var response = await _client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value) : null;
    }

    private string AccessPath() => $"/externo/ceses/acceso?t={Uri.EscapeDataString(_token)}";
    private string VerificationPath() => $"/externo/ceses/verificacion?t={Uri.EscapeDataString(_token)}";

    private string LastCode()
    {
        var body = _factory.Mail.Last?.Body ?? string.Empty;
        var match = Regex.Match(body, "<strong>(\\d{6})</strong>");
        Assert.True(match.Success, "No se encontró el código OTP en el correo de prueba.");
        return match.Groups[1].Value;
    }
}
