using System.Security.Claims;
using Ibr.Application.Auth;
using Ibr.Application.Portals;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Auth;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Portals;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

/// <summary>
/// El portal que se VE es el del usuario efectivo: suplantar a un colaborador de un solo portal
/// devuelve solo ese portal; al salir vuelve el menú del admin; A y B no comparten caché.
/// </summary>
public sealed class EffectiveUserPortalTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private IbrDbContext _db = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.Now);
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(_options);
        await _db.Database.EnsureCreatedAsync();

        var stamp = DateTime.UtcNow;
        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true, CreatedAt = stamp, UpdatedAt = stamp });
        _db.Employees.AddRange(
            Employee(10, "Admin Diez", stamp),
            Employee(11, "Colaborador Once", stamp),
            Employee(12, "Colaborador Doce", stamp));

        var user1 = new AppUser { UserId = 1, EmployeeId = 10, EmailCorporativo = "admin@ibr.com.pe", IsActive = true, CreatedAt = stamp, UpdatedAt = stamp };
        var user2 = new AppUser { UserId = 2, EmployeeId = 11, EmailCorporativo = "once@ibr.com.pe", IsActive = true, CreatedAt = stamp, UpdatedAt = stamp };
        var user3 = new AppUser { UserId = 3, EmployeeId = 12, EmailCorporativo = "doce@ibr.com.pe", IsActive = true, CreatedAt = stamp, UpdatedAt = stamp };
        _db.AppUsers.AddRange(user1, user2, user3);

        _db.Portals.AddRange(
            Portal(100, "control-vacaciones", stamp),
            Portal(200, "remuneraciones", stamp),
            Portal(300, "gestion-maestros", stamp));
        await _db.SaveChangesAsync();

        _db.Set<Dictionary<string, object>>("UserPortal").AddRange(
            Link(1, 100, stamp), Link(1, 200, stamp), Link(1, 300, stamp),
            Link(2, 100, stamp),
            Link(3, 300, stamp));
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Impersonating_a_single_portal_collaborator_changes_the_effective_menu()
    {
        var (accessor, portals) = CreateServices();

        var admin = await accessor.ResolveAsync(Principal(1, 10));
        var impersonated = await accessor.ResolveAsync(Principal(1, 10, impersonatedEmployeeId: 11));

        Assert.Equal(2, impersonated.UserId);
        Assert.Equal("Colaborador Once", impersonated.FullName);
        Assert.True(impersonated.IsImpersonating);

        Assert.Equal(3, (await portals.GetPortalsAsync(admin.UserId!.Value)).Count(p => p.HasAccess));
        var effectivePortals = await portals.GetPortalsAsync(impersonated.UserId!.Value);
        Assert.Single(effectivePortals.Where(p => p.HasAccess));
        Assert.Equal("control-vacaciones", effectivePortals.Single(p => p.HasAccess).Code);
    }

    [Fact]
    public async Task A_and_b_do_not_share_cached_portals()
    {
        var (accessor, portals) = CreateServices();

        var impersonatingA = await accessor.ResolveAsync(Principal(1, 10, impersonatedEmployeeId: 11));
        var impersonatingB = await accessor.ResolveAsync(Principal(1, 10, impersonatedEmployeeId: 12));

        var a = await portals.GetPortalsAsync(impersonatingA.UserId!.Value);
        var b = await portals.GetPortalsAsync(impersonatingB.UserId!.Value);

        Assert.Equal("control-vacaciones", a.Single(p => p.HasAccess).Code);
        Assert.Equal("gestion-maestros", b.Single(p => p.HasAccess).Code);
        Assert.DoesNotContain(b.Where(p => p.HasAccess), p => p.Code == "control-vacaciones");
    }

    [Fact]
    public async Task Returning_to_the_actor_restores_the_admin_menu()
    {
        var (accessor, portals) = CreateServices();

        _ = await accessor.ResolveAsync(Principal(1, 10, impersonatedEmployeeId: 11));
        var admin = await accessor.ResolveAsync(Principal(1, 10));

        var adminPortals = await portals.GetPortalsAsync(admin.UserId!.Value);
        Assert.Equal(3, adminPortals.Count(p => p.HasAccess));
    }

    private (ICurrentUserAccessor Accessor, IPortalService Portals) CreateServices()
    {
        var factory = new TestDbContextFactory(_options);
        var cache = new MemoryCache(new MemoryCacheOptions());
        var portals = new PortalService(factory, cache);
        var accessor = new CurrentUserAccessor(
            new AppUserDirectory(factory),
            portals,
            new StubImpersonationService(active: true),
            cache,
            Options.Create(new SecurityOptions { EffectiveContextSeconds = 60 }));
        return (accessor, portals);
    }

    private static ClaimsPrincipal Principal(int userId, int? employeeId, int? impersonatedEmployeeId = null)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId.ToString()) };
        if (employeeId is { } real) claims.Add(new Claim(AuthClaims.EmployeeId, real.ToString()));
        if (impersonatedEmployeeId is { } impersonated)
        {
            claims.Add(new Claim(AuthClaims.ImpersonatedEmployeeId, impersonated.ToString()));
            claims.Add(new Claim(AuthClaims.ImpersonationLogId, "1"));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private static Employee Employee(int id, string name, DateTime stamp) => new()
    {
        EmployeeId = id, CompanyId = 2, FullName = name, Email = $"{id}@ibr.com.pe",
        Status = "activo", LastSyncAt = stamp
    };

    private static Portal Portal(int id, string code, DateTime stamp) => new()
    {
        PortalId = id, Code = code, Name = code, ColorHex = "#123456", Status = "Disponible",
        IsActive = true, CreatedAt = stamp,
        Sections =
        [
            new PortalSection
            {
                SectionId = id + 1, Title = code, Route = "/" + code, Status = "Activo",
                IsActive = true, DisplayOrder = 1
            }
        ]
    };

    private static Dictionary<string, object> Link(int userId, int portalId, DateTime stamp) => new()
    {
        ["UserId"] = userId, ["PortalId"] = portalId, ["AssignedAt"] = stamp
    };
}
