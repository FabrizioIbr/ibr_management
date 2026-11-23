using System.Net;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;

namespace Ibr.Tests.Web;

public sealed class ApiHostSmokeTests : IAsyncLifetime
{
    private IbrWebApplicationFactory _factory = null!;

    public async Task InitializeAsync()
    {
        _factory = new IbrWebApplicationFactory();
        await _factory.SeedAsync(_ => Task.CompletedTask);
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Api_without_session_returns_401()
    {
        using var client = _factory.CreateApiClient();

        var response = await client.GetAsync("/api/users");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Health_live_is_anonymous_and_ready_requires_session()
    {
        using var client = _factory.CreateApiClient();

        using var live = await client.GetAsync("/health/live");
        using var readyAnonymous = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("{\"status\":\"ok\"}", await live.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, readyAnonymous.StatusCode);
    }

    [Fact]
    public async Task Api_with_identity_reaches_the_controller()
    {
        await _factory.SeedAsync(async db =>
        {
            var stamp = DateTime.UtcNow;
            db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true, CreatedAt = stamp, UpdatedAt = stamp });
            db.Employees.Add(new Employee { EmployeeId = 10, CompanyId = 2, FullName = "Ada Lovelace", Email = "ada@ibr.com.pe", Status = "activo", LastSyncAt = stamp });
            db.Positions.Add(new Position { PositionId = 1, PositionName = "Analista" });
            db.Users.Add(new User
            {
                UserId = 1, FirstName = "Ada", LastName = "Lovelace",
                Email = "ada@ibr.com.pe", PositionId = 1, IsActive = true, CreatedAt = stamp
            });
            db.AppUsers.Add(new AppUser
            {
                UserId = 1, EmployeeId = 10, EmailCorporativo = "ada@ibr.com.pe", IsActive = true,
                CreatedAt = stamp, UpdatedAt = stamp
            });
            var portal = new Portal
            {
                PortalId = 1, Code = "gestion-maestros", Name = "Gestión Maestros", ColorHex = "#123456", Status = "Disponible",
                IsActive = true, CreatedAt = stamp,
                Sections =
                [
                    new PortalSection
                    {
                        SectionId = 1, Title = "Secciones", Route = "/admin/secciones",
                        Status = "Activo", IsActive = true, DisplayOrder = 1
                    }
                ]
            };
            db.Portals.Add(portal);
            await db.SaveChangesAsync();
            db.Set<Dictionary<string, object>>("UserPortal").Add(
                new Dictionary<string, object> { ["UserId"] = 1, ["PortalId"] = 1, ["AssignedAt"] = stamp });
            await db.SaveChangesAsync();
        });

        using var client = _factory.CreateApiClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/users");
        request.Headers.Add(TestAuthHandler.UserIdHeader, "1");
        request.Headers.Add(TestAuthHandler.EmployeeIdHeader, "10");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Health_ready_returns_ok_with_session()
    {
        await _factory.SeedAsync(async db =>
        {
            var stamp = DateTime.UtcNow;
            db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true, CreatedAt = stamp, UpdatedAt = stamp });
            db.Employees.Add(new Employee { EmployeeId = 10, CompanyId = 2, FullName = "Ada Lovelace", Email = "ada@ibr.com.pe", Status = "activo", LastSyncAt = stamp });
            db.AppUsers.Add(new AppUser
            {
                UserId = 1, EmployeeId = 10, EmailCorporativo = "ada@ibr.com.pe", IsActive = true,
                CreatedAt = stamp, UpdatedAt = stamp
            });
            await db.SaveChangesAsync();
        });

        using var client = _factory.CreateApiClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        request.Headers.Add(TestAuthHandler.UserIdHeader, "1");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{\"status\":\"ok\"}", await response.Content.ReadAsStringAsync());
    }
}
