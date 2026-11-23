using Ibr.Application.Auth;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Auth;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ibr.Tests;

public sealed class AuthServiceTests : IAsyncLifetime
{
    private const string TenantId = "11111111-1111-1111-1111-111111111111";
    private const string ObjectId = "22222222-2222-2222-2222-222222222222";
    private const string CorporateEmail = "fabrizio.diaz@ibr.com.pe";

    private SqliteConnection _connection = null!;
    private IbrDbContext _dbContext = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private FixedClock _clock = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();

        var options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .Options;
        _options = options;

        _dbContext = new IbrDbContext(options);
        _clock = new FixedClock(new DateTimeOffset(2026, 11, 11, 12, 0, 0, TimeSpan.Zero));
        await _dbContext.Database.EnsureCreatedAsync();

        var stamp = _clock.GetUtcNow().UtcDateTime;
        _dbContext.Companies.Add(new Company
        {
            CompanyId = 2,
            Name = "IBR Perú",
            IsActive = true,
            CreatedAt = stamp,
            UpdatedAt = stamp
        });
        _dbContext.Employees.Add(new Employee
        {
            EmployeeId = 10,
            CompanyId = 2,
            FullName = "Fabrizio Díaz",
            Email = CorporateEmail,
            LastSyncAt = stamp
        });

        _dbContext.AppUsers.AddRange(
            new AppUser
            {
                UserId = 1,
                EmployeeId = 10,
                Email = CorporateEmail,
                EmailCorporativo = CorporateEmail,
                IsActive = true,
                CanImpersonate = true,
                AuthenticationSource = AppUserAuthentication.Local,
                CreatedAt = stamp,
                UpdatedAt = stamp
            },
            new AppUser
            {
                UserId = 2,
                Email = "inactivo@ibr.com.pe",
                EmailCorporativo = "inactivo@ibr.com.pe",
                IsActive = false,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            },
            new AppUser
            {
                UserId = 3,
                Email = "vinculado@ibr.com.pe",
                EmailCorporativo = "vinculado@ibr.com.pe",
                ExternalProvider = AuthService.EntraProvider,
                ExternalSubject = $"{TenantId}:otro-sujeto",
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            },
            new AppUser
            {
                UserId = 4,
                Email = "solo-buk@ibr.com.pe",
                EmailCorporativo = null,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });

        await _dbContext.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Entra_login_links_the_account_and_returns_session_data()
    {
        var result = await CreateService().ResolveEntraUserAsync(TenantId, ObjectId, CorporateEmail);

        Assert.NotNull(result);
        Assert.Equal(1, result.Id);
        Assert.Equal(10, result.EmployeeId);
        Assert.Equal("Fabrizio Díaz", result.FullName);
        Assert.True(result.CanImpersonate);
        Assert.Equal(AuthUserStore.App, result.Store);

        var stored = await _dbContext.AppUsers.AsNoTracking().SingleAsync(user => user.UserId == 1);
        Assert.Equal(AuthService.EntraProvider, stored.ExternalProvider);
        Assert.Equal($"{TenantId}:{ObjectId}", stored.ExternalSubject);
        Assert.Equal(AppUserAuthentication.EntraId, stored.AuthenticationSource);
    }

    [Fact]
    public async Task Unknown_email_is_rejected()
    {
        var result = await CreateService().ResolveEntraUserAsync(TenantId, ObjectId, "desconocido@ibr.com.pe");

        Assert.Null(result);
    }

    [Fact]
    public async Task Inactive_account_is_rejected()
    {
        var result = await CreateService().ResolveEntraUserAsync(TenantId, ObjectId, "inactivo@ibr.com.pe");

        Assert.Null(result);
    }

    [Fact]
    public async Task Account_linked_to_another_subject_is_rejected()
    {
        var result = await CreateService().ResolveEntraUserAsync(TenantId, ObjectId, "vinculado@ibr.com.pe");

        Assert.Null(result);

        var stored = await _dbContext.AppUsers.AsNoTracking().SingleAsync(user => user.UserId == 3);
        Assert.Equal($"{TenantId}:otro-sujeto", stored.ExternalSubject);
    }

    [Fact]
    public async Task Matches_by_buk_email_when_there_is_no_corporate_email()
    {
        var result = await CreateService().ResolveEntraUserAsync(TenantId, ObjectId, "solo-buk@ibr.com.pe");

        Assert.NotNull(result);
        Assert.Equal(4, result.Id);
        Assert.Equal("solo-buk@ibr.com.pe", result.Email);
    }

    [Fact]
    public async Task Duplicate_email_is_rejected_instead_of_guessed()
    {
        _dbContext.AppUsers.Add(new AppUser
        {
            UserId = 5,
            Email = "otro-correo@ibr.com.pe",
            EmailCorporativo = CorporateEmail,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await _dbContext.SaveChangesAsync();

        var result = await CreateService().ResolveEntraUserAsync(TenantId, ObjectId, CorporateEmail);

        Assert.Null(result);
    }

    [Fact]
    public async Task Subject_without_tenant_or_object_id_is_rejected()
    {
        var service = CreateService();

        Assert.Null(await service.ResolveEntraUserAsync(string.Empty, ObjectId, CorporateEmail));
        Assert.Null(await service.ResolveEntraUserAsync(TenantId, string.Empty, CorporateEmail));
    }

    private AuthService CreateService() =>
        new(new TestDbContextFactory(_options), _clock, NullLogger<AuthService>.Instance);
}
