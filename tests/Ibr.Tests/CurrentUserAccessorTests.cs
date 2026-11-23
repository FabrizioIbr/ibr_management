using System.Security.Claims;
using Ibr.Application.Auth;
using Ibr.Application.Portals;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Auth;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class CurrentUserAccessorTests : IAsyncLifetime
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
            new Employee { EmployeeId = 10, CompanyId = 2, FullName = "Ada Lovelace", Email = "ada@ibr.com.pe", Status = "activo", LastSyncAt = stamp },
            new Employee { EmployeeId = 11, CompanyId = 2, FullName = "Cesado", Email = "cesado@ibr.com.pe", Status = "inactivo", LastSyncAt = stamp });
        _db.AppUsers.AddRange(
            new AppUser { UserId = 1, EmployeeId = 10, EmailCorporativo = "ada@ibr.com.pe", IsActive = true, CreatedAt = stamp, UpdatedAt = stamp },
            new AppUser { UserId = 2, EmployeeId = 11, EmailCorporativo = "cesado@ibr.com.pe", IsActive = false, CreatedAt = stamp, UpdatedAt = stamp });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Resolves_the_effective_account_of_the_real_employee()
    {
        var context = await CreateAccessor(seconds: 60).ResolveAsync(Principal(userId: 1, employeeId: 10));

        Assert.Equal(1, context.UserId);
        Assert.Equal(10, context.EmployeeId);
        Assert.Equal("Ada Lovelace", context.FullName);
        Assert.False(context.IsImpersonating);
        Assert.Equal(AppUserResolution.Exact, context.Resolution);
    }

    [Fact]
    public async Task Inactive_impersonated_account_resolves_to_empty_and_flags_impersonation()
    {
        var context = await CreateAccessor(seconds: 60).ResolveAsync(
            Principal(userId: 1, employeeId: 10, impersonatedEmployeeId: 11));

        Assert.Null(context.UserId);
        Assert.True(context.IsImpersonating);
    }

    [Fact]
    public async Task Deactivating_the_effective_account_denies_after_the_short_ttl()
    {
        var accessor = CreateAccessor(seconds: 1);
        var principal = Principal(userId: 1, employeeId: 10);

        Assert.NotNull(await accessor.ResolveAsync(principal));

        var stored = await _db.AppUsers.SingleAsync(user => user.UserId == 1);
        stored.IsActive = false;
        await _db.SaveChangesAsync();

        await Task.Delay(TimeSpan.FromMilliseconds(1200));

        var context = await accessor.ResolveAsync(principal);
        Assert.Null(context.UserId);
    }

    [Fact]
    public async Task Expired_impersonation_falls_back_to_the_real_employee()
    {
        var context = await CreateAccessor(seconds: 60, impersonationActive: false)
            .ResolveAsync(Principal(userId: 1, employeeId: 10, impersonatedEmployeeId: 11));

        Assert.False(context.IsImpersonating);
        Assert.Equal(10, context.EmployeeId);
    }

    private CurrentUserAccessor CreateAccessor(int seconds, bool impersonationActive = true) => new(
        new AppUserDirectory(new TestDbContextFactory(_options)),
        new StubPortalService(),
        new StubImpersonationService(impersonationActive),
        new MemoryCache(new MemoryCacheOptions()),
        Options.Create(new SecurityOptions { EffectiveContextSeconds = seconds }));

    private static ClaimsPrincipal Principal(int userId, int? employeeId, int? impersonatedEmployeeId = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString())
        };
        if (employeeId is { } real) claims.Add(new Claim(AuthClaims.EmployeeId, real.ToString()));
        if (impersonatedEmployeeId is { } impersonated)
        {
            claims.Add(new Claim(AuthClaims.ImpersonatedEmployeeId, impersonated.ToString()));
            claims.Add(new Claim(AuthClaims.ImpersonationLogId, "1"));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private sealed class StubPortalService : IPortalService
    {
        public long CacheVersion => 0;
        public Task<IReadOnlyList<PortalDto>> GetPortalsAsync(int userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PortalDto>>([]);
        public void InvalidateCache(int userId) { }
    }
}
