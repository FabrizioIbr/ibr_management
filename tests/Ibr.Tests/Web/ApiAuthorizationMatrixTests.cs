using System.Net;
using System.Net.Http.Json;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ibr.Tests.Web;

/// <summary>
/// Matriz de autorización de la API (3A). Un usuario sin sesión recibe 401; con sesión sin portal,
/// 403; un recurso de otra empresa o fuera de alcance responde 404 igual que uno inexistente.
/// </summary>
public sealed class ApiAuthorizationMatrixTests : IAsyncLifetime
{
    private IbrWebApplicationFactory _factory = null!;

    private static readonly (string Method, string Path)[] Endpoints =
    [
        ("GET", "/api/remuneraciones/empleados"),
        ("GET", "/api/remuneraciones/periodos"),
        ("GET", "/api/remuneraciones/empleados/40/detalle"),
        ("GET", "/api/remuneraciones/empleados/40/conciliacion"),
        ("GET", "/api/remuneraciones/conciliacion?concepto=C1"),
        ("GET", "/api/remuneraciones/auditoria-global"),
        ("PUT", "/api/remuneraciones/ledger/999/celda"),
        ("POST", "/api/remuneraciones/sync-empleado/40"),
        ("DELETE", "/api/remuneraciones/auditoria/40"),
        ("GET", "/api/vacations/kpis"),
        ("GET", "/api/vacations/requests"),
        ("GET", "/api/vacations/employees"),
        ("GET", "/api/vacations/employees/40"),
        ("GET", "/api/users")
    ];

    public async Task InitializeAsync()
    {
        _factory = new IbrWebApplicationFactory();
        await _factory.SeedAsync(SeedAsync);
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Without_session_all_endpoints_return_401()
    {
        using var client = _factory.CreateApiClient();

        foreach (var (method, path) in Endpoints)
        {
            using var response = await SendAsync(client, method, path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task Inactive_user_gets_403_on_all_endpoints()
    {
        using var client = ClientFor(userId: 3, employeeId: 11);

        foreach (var (method, path) in Endpoints)
        {
            using var response = await SendAsync(client, method, path);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path} => {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task Authenticated_user_without_portals_gets_403_on_all_endpoints()
    {
        using var client = ClientFor(userId: 2, employeeId: 11);

        foreach (var (method, path) in Endpoints)
        {
            using var response = await SendAsync(client, method, path);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path} => {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task User_with_portals_is_not_forbidden_on_their_area()
    {
        using var client = ClientFor(userId: 1, employeeId: 40);

        foreach (var path in new[]
                 {
                     "/api/remuneraciones/empleados",
                     "/api/remuneraciones/periodos",
                     "/api/remuneraciones/empleados/40/detalle",
                     "/api/remuneraciones/empleados/40/conciliacion",
                     "/api/remuneraciones/conciliacion?concepto=C1",
                     "/api/remuneraciones/auditoria-global",
                     "/api/vacations/kpis",
                     "/api/vacations/requests",
                     "/api/vacations/employees",
                     "/api/vacations/employees/40",
                     "/api/users"
                 })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task Vacations_boss_can_only_reach_their_team()
    {
        using var client = ClientFor(userId: 4, employeeId: 10);

        using var member = await client.GetAsync("/api/vacations/employees/11");
        using var stranger = await client.GetAsync("/api/vacations/employees/20");
        using var foreign = await client.GetAsync("/api/vacations/employees/30");

        Assert.Equal(HttpStatusCode.OK, member.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [Fact]
    public async Task Vacations_global_reads_are_scoped_for_a_boss()
    {
        using var client = ClientFor(userId: 4, employeeId: 10);

        var employees = await client.GetStringAsync("/api/vacations/employees");
        using var requests = await client.GetAsync("/api/vacations/requests");
        using var kpis = await client.GetAsync("/api/vacations/kpis");

        Assert.Contains("Miembro Once", employees);
        Assert.DoesNotContain("Ajeno Veinte", employees);
        Assert.DoesNotContain("Externo Treinta", employees);
        Assert.Equal(HttpStatusCode.OK, requests.StatusCode);
        Assert.Equal(HttpStatusCode.OK, kpis.StatusCode);
    }

    [Fact]
    public async Task Foreign_company_is_404_like_a_missing_id()
    {
        using var client = ClientFor(userId: 1, employeeId: 40);

        using var detail = await client.GetAsync("/api/remuneraciones/empleados/30/detalle");
        using var conciliacion = await client.GetAsync("/api/remuneraciones/empleados/30/conciliacion");
        using var sync = await client.PostAsync("/api/remuneraciones/sync-empleado/30", null);
        using var delete = await client.DeleteAsync("/api/remuneraciones/auditoria/30");
        using var missing = await client.GetAsync("/api/remuneraciones/empleados/9999/detalle");

        Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, conciliacion.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, sync.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Deleting_audit_requires_the_highest_role()
    {
        using var portalOnly = ClientFor(userId: 4, employeeId: 10);
        using var admin = ClientFor(userId: 1, employeeId: 40);

        using var denied = await portalOnly.DeleteAsync("/api/remuneraciones/auditoria/40");
        using var allowed = await admin.DeleteAsync("/api/remuneraciones/auditoria/40");

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task Resource_less_reads_only_expose_company_two()
    {
        using var client = ClientFor(userId: 1, employeeId: 40);

        var remuneraciones = await client.GetStringAsync("/api/remuneraciones/empleados");
        var vacaciones = await client.GetStringAsync("/api/vacations/employees");

        Assert.DoesNotContain("Externo Treinta", remuneraciones);
        Assert.DoesNotContain("Externo Treinta", vacaciones);
        Assert.Contains("Miembro Once", vacaciones);
    }

    [Fact]
    public async Task Impersonation_without_permission_returns_403()
    {
        using var client = ClientFor(userId: 2, employeeId: 11);

        using var response = await client.PostAsJsonAsync("/api/impersonation", new { employeeId = 10 });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Authorization_depends_on_portal_code_not_on_section_routes()
    {
        using var client = ClientFor(userId: 1, employeeId: 40);

        using var before = await client.GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        // Editar la ruta de la sección (como en Gestión Maestros) no cambia la autorización.
        await _factory.SeedAsync(async db =>
        {
            var section = await db.PortalSections.SingleAsync(item => item.Route == "/admin/secciones");
            section.Route = "/ruta-editada-por-admin";
            await db.SaveChangesAsync();
        });
        InvalidatePortalCache(1);

        using var afterRoute = await client.GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.OK, afterRoute.StatusCode);

        // Cambiar el código estable del portal sí cambia la autorización.
        await _factory.SeedAsync(async db =>
        {
            var portal = await db.Portals.SingleAsync(item => item.Code == "gestion-maestros");
            portal.Code = "otro-codigo";
            await db.SaveChangesAsync();
        });
        InvalidatePortalCache(1);

        using var afterCode = await client.GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.Forbidden, afterCode.StatusCode);
    }

    private void InvalidatePortalCache(int userId)
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Ibr.Application.Portals.IPortalService>().InvalidateCache(userId);
    }

    [Fact]
    public async Task Actor_can_start_and_stop_impersonation()
    {
        using var client = ClientFor(userId: 1, employeeId: 40);
        var token = await GetAntiforgeryTokenAsync(client);

        using var startRequest = new HttpRequestMessage(HttpMethod.Post, "/api/impersonation")
        {
            Content = JsonContent.Create(new { employeeId = 11 })
        };
        startRequest.Headers.Add("RequestVerificationToken", token);
        using var start = await client.SendAsync(startRequest);
        Assert.True(start.IsSuccessStatusCode, await start.Content.ReadAsStringAsync());

        using var stopRequest = new HttpRequestMessage(HttpMethod.Post, "/api/impersonation/stop");
        stopRequest.Headers.Add(TestAuthHandler.UserIdHeader, "1");
        stopRequest.Headers.Add(TestAuthHandler.EmployeeIdHeader, "40");
        stopRequest.Headers.Add("X-Test-ImpersonatedEmployeeId", "11");
        stopRequest.Headers.Add("X-Test-ImpersonationLogId", "1");
        stopRequest.Headers.Add("RequestVerificationToken", token);
        using var stop = await client.SendAsync(stopRequest);

        Assert.True(stop.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Impersonation_start_stop_and_renew_without_token_are_400()
    {
        using var client = ClientFor(userId: 1, employeeId: 40);

        using var start = await client.PostAsJsonAsync("/api/impersonation", new { employeeId = 11 });
        Assert.Equal(HttpStatusCode.BadRequest, start.StatusCode);

        using var stop = new HttpRequestMessage(HttpMethod.Post, "/api/impersonation/stop");
        AddImpersonationHeaders(stop, userId: 1, employeeId: 40, impersonatedEmployeeId: 11, logId: 1);
        using var stopResponse = await client.SendAsync(stop);
        Assert.Equal(HttpStatusCode.BadRequest, stopResponse.StatusCode);

        using var renew = new HttpRequestMessage(HttpMethod.Post, "/api/impersonation/renew");
        AddImpersonationHeaders(renew, userId: 1, employeeId: 40, impersonatedEmployeeId: 11, logId: 1);
        using var renewResponse = await client.SendAsync(renew);
        Assert.Equal(HttpStatusCode.BadRequest, renewResponse.StatusCode);
    }

    [Fact]
    public async Task Renew_with_a_valid_token_succeeds()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IbrDbContext>();
        var log = new ImpersonationLog
        {
            AdminUserId = 1,
            ImpersonatedEmployeeId = 11,
            StartedAt = DateTime.UtcNow
        };
        db.ImpersonationLogs.Add(log);
        await db.SaveChangesAsync();

        using var client = ClientFor(userId: 1, employeeId: 40);
        var token = await GetAntiforgeryTokenAsync(client);

        using var renew = new HttpRequestMessage(HttpMethod.Post, "/api/impersonation/renew");
        AddImpersonationHeaders(renew, userId: 1, employeeId: 40, impersonatedEmployeeId: 11, logId: log.ImpersonationId);
        renew.Headers.Add("RequestVerificationToken", token);
        using var response = await client.SendAsync(renew);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<string> GetAntiforgeryTokenAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/impersonation/antiforgery");
        response.EnsureSuccessStatusCode();
        var dto = await response.Content.ReadFromJsonAsync<TokenDto>();
        return dto?.Token ?? throw new InvalidOperationException("Sin token antiforgery.");
    }

    private static void AddImpersonationHeaders(
        HttpRequestMessage request, int userId, int employeeId, int impersonatedEmployeeId, int logId)
    {
        request.Headers.Add(TestAuthHandler.UserIdHeader, userId.ToString());
        request.Headers.Add(TestAuthHandler.EmployeeIdHeader, employeeId.ToString());
        request.Headers.Add("X-Test-ImpersonatedEmployeeId", impersonatedEmployeeId.ToString());
        request.Headers.Add("X-Test-ImpersonationLogId", logId.ToString());
    }

    private sealed record TokenDto(string Token);

    [Fact]
    public async Task Effective_roles_are_used_under_impersonation()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IbrDbContext>();
        var log = new ImpersonationLog
        {
            AdminUserId = 1,
            ImpersonatedEmployeeId = 11,
            StartedAt = DateTime.UtcNow
        };
        db.ImpersonationLogs.Add(log);
        await db.SaveChangesAsync();

        using var admin = ClientFor(userId: 1, employeeId: 40);
        using var impersonating = ClientFor(userId: 1, employeeId: 40);
        impersonating.DefaultRequestHeaders.Add("X-Test-ImpersonatedEmployeeId", "11");
        impersonating.DefaultRequestHeaders.Add("X-Test-ImpersonationLogId", log.ImpersonationId.ToString());

        using var adminResponse = await admin.GetAsync("/api/base-maestra/previsualizar");
        using var impersonatedResponse = await impersonating.GetAsync("/api/base-maestra/previsualizar");

        Assert.NotEqual(HttpStatusCode.Forbidden, adminResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, impersonatedResponse.StatusCode);
    }

    [Fact]
    public async Task Effective_employee_from_another_company_gets_404()
    {
        using var client = ClientFor(userId: 5, employeeId: 30);

        using var matriz = await client.GetAsync("/api/planificacion/matriz");
        using var dashboard = await client.GetAsync("/api/vacaciones/dashboard");
        using var periods = await client.GetAsync("/api/vacaciones/periodos/30");

        Assert.Equal(HttpStatusCode.NotFound, matriz.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, dashboard.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, periods.StatusCode);
    }

    [Fact]
    public async Task Team_scope_excludes_other_company_employees()
    {
        using var client = ClientFor(userId: 4, employeeId: 10);

        var body = await client.GetStringAsync("/api/vacaciones/saldos");

        Assert.DoesNotContain("Externo Treinta", body);
    }

    [Fact]
    public async Task Foreign_target_is_404_even_for_an_admin()
    {
        using var client = ClientFor(userId: 1, employeeId: 40);

        using var periods = await client.GetAsync("/api/vacaciones/periodos/30");

        Assert.Equal(HttpStatusCode.NotFound, periods.StatusCode);
    }

    [Fact]
    public async Task Integrations_require_the_effective_admin_role()
    {
        using var portalUser = ClientFor(userId: 4, employeeId: 10);
        using var admin = ClientFor(userId: 1, employeeId: 40);

        using var denied = await portalUser.PostAsync("/api/integrations/connections/1/test", null);
        using var allowed = await admin.PostAsync("/api/integrations/connections/1/test", null);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, allowed.StatusCode);
    }

    private HttpClient ClientFor(int userId, int employeeId)
    {
        var client = _factory.CreateApiClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.EmployeeIdHeader, employeeId.ToString());
        return client;
    }

    [Theory]
    [InlineData("POST", "/api/remuneraciones/sync-empleado/10")]
    [InlineData("PUT", "/api/remuneraciones/ledger/1/celda")]
    [InlineData("DELETE", "/api/remuneraciones/auditoria/10")]
    public async Task Writes_under_impersonation_are_403(string method, string path)
    {
        using var client = ImpersonatingClient(userId: 1, employeeId: 40, impersonatedEmployeeId: 40);

        using var response = await SendAsync(client, method, path);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(
            "Modo lectura: no se permiten cambios durante la suplantación.",
            (await response.Content.ReadFromJsonAsync<MessageDto>())?.Message);
    }

    [Fact]
    public async Task Reads_under_impersonation_still_work()
    {
        using var client = ImpersonatingClient(userId: 4, employeeId: 10, impersonatedEmployeeId: 20);

        using var response = await client.GetAsync("/api/vacaciones/dashboard");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private HttpClient ImpersonatingClient(int userId, int employeeId, int impersonatedEmployeeId)
    {
        var client = ClientFor(userId, employeeId);
        client.DefaultRequestHeaders.Add("X-Test-ImpersonatedEmployeeId", impersonatedEmployeeId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-ImpersonationLogId", "1");
        return client;
    }

    private sealed record MessageDto(string Message);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string path) =>
        method switch
        {
            "GET" => await client.GetAsync(path),
            "DELETE" => await client.DeleteAsync(path),
            "POST" => await client.PostAsync(path, null),
            "PUT" => await client.PutAsJsonAsync(path, new { campo = "Ganadas", valor = 0 }),
            _ => throw new ArgumentOutOfRangeException(nameof(method))
        };

    private static async Task SeedAsync(IbrDbContext db)
    {
        var stamp = DateTime.UtcNow;
        db.Companies.AddRange(
            new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true, CreatedAt = stamp, UpdatedAt = stamp },
            new Company { CompanyId = 3, Name = "Otra empresa", IsActive = true, CreatedAt = stamp, UpdatedAt = stamp });

        db.Employees.AddRange(
            Employee(10, 2, "Jefe Diez", bossId: null, stamp),
            Employee(11, 2, "Miembro Once", bossId: 10, stamp),
            Employee(20, 2, "Ajeno Veinte", bossId: null, stamp),
            Employee(30, 3, "Externo Treinta", bossId: 10, stamp),
            Employee(40, 2, "Admin Cuarenta", bossId: null, stamp));

        var adminRole = new Role { RoleId = 1, RoleName = "System_Admin" };

        db.AppUsers.AddRange(
            new AppUser
            {
                UserId = 1, EmployeeId = 40, EmailCorporativo = "admin@ibr.com.pe", IsActive = true, CanImpersonate = true,
                Roles = [adminRole], CreatedAt = stamp, UpdatedAt = stamp
            },
            new AppUser
            {
                UserId = 2, EmployeeId = 11, EmailCorporativo = "sin.portal@ibr.com.pe", IsActive = true,
                CreatedAt = stamp, UpdatedAt = stamp
            },
            new AppUser
            {
                UserId = 3, EmployeeId = 11, EmailCorporativo = "inactivo2@ibr.com.pe", IsActive = false,
                CreatedAt = stamp, UpdatedAt = stamp
            },
            new AppUser
            {
                UserId = 4, EmployeeId = 10, EmailCorporativo = "jefe@ibr.com.pe", IsActive = true,
                CreatedAt = stamp, UpdatedAt = stamp
            },
            new AppUser
            {
                UserId = 5, EmployeeId = 30, EmailCorporativo = "externo2@ibr.com.pe", IsActive = true,
                CreatedAt = stamp, UpdatedAt = stamp
            });

        var vacaciones = Portal(100, "Control de vacaciones", "#123456", stamp, "/control-vacaciones/dashboard", 1);
        var remuneraciones = Portal(200, "Remuneraciones IBR", "#234567", stamp, "/remuneraciones/vacaciones", 2);
        var maestros = Portal(300, "Gestión Maestros", "#345678", stamp, "/admin/secciones", 3);
        db.Portals.AddRange(vacaciones, remuneraciones, maestros);
        await db.SaveChangesAsync();

        // El admin ve los tres portales; el jefe solo Vacaciones.
        db.Set<Dictionary<string, object>>("UserPortal").AddRange(
            new Dictionary<string, object> { ["UserId"] = 1, ["PortalId"] = 100, ["AssignedAt"] = stamp },
            new Dictionary<string, object> { ["UserId"] = 1, ["PortalId"] = 200, ["AssignedAt"] = stamp },
            new Dictionary<string, object> { ["UserId"] = 1, ["PortalId"] = 300, ["AssignedAt"] = stamp },
            new Dictionary<string, object> { ["UserId"] = 4, ["PortalId"] = 100, ["AssignedAt"] = stamp },
            new Dictionary<string, object> { ["UserId"] = 5, ["PortalId"] = 100, ["AssignedAt"] = stamp });

        await db.SaveChangesAsync();
    }

    private static Employee Employee(int id, int companyId, string name, int? bossId, DateTime stamp) => new()
    {
        EmployeeId = id,
        CompanyId = companyId,
        FullName = name,
        Email = $"{name.Replace(' ', '.').ToLowerInvariant()}@ibr.com.pe",
        Status = "activo",
        BossId = bossId,
        LastSyncAt = stamp
    };

    private static Portal Portal(int id, string name, string color, DateTime stamp, string route, int order) => new()
    {
        PortalId = id,
        Name = name,
        Code = id switch
        {
            100 => "control-vacaciones",
            200 => "remuneraciones",
            300 => "gestion-maestros",
            _ => null
        },
        ColorHex = color,
        Status = "Disponible",
        IsActive = true,
        CreatedAt = stamp,
        Sections =
        [
            new PortalSection
            {
                SectionId = id + 1,
                Title = name + " inicio",
                Route = route,
                Status = "Activo",
                IsActive = true,
                DisplayOrder = order
            }
        ]
    };
}
