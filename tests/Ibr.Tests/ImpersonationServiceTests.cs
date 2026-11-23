using Ibr.Application.Auth;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Auth;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class ImpersonationServiceTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private IbrDbContext _dbContext = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private FixedClock _clock = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();

        _options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new IbrDbContext(_options);
        _clock = new FixedClock(new DateTimeOffset(2026, 11, 11, 12, 0, 0, TimeSpan.Zero));
        await _dbContext.Database.EnsureCreatedAsync();

        var stamp = _clock.GetUtcNow().UtcDateTime;
        _dbContext.Companies.AddRange(
            new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true, CreatedAt = stamp, UpdatedAt = stamp },
            new Company { CompanyId = 3, Name = "Otra empresa", IsActive = true, CreatedAt = stamp, UpdatedAt = stamp });

        _dbContext.Employees.AddRange(
            new Employee { EmployeeId = 10, CompanyId = 2, FullName = "Fabrizio Díaz", Email = "fabrizio.diaz@ibr.com.pe", LastSyncAt = stamp },
            new Employee { EmployeeId = 20, CompanyId = 2, FullName = "Erick Escalante", Email = "erick.escalante@ibr.com.pe", LastSyncAt = stamp },
            new Employee { EmployeeId = 30, CompanyId = 3, FullName = "Externo", Email = "externo@example.test", LastSyncAt = stamp },
            new Employee { EmployeeId = 40, CompanyId = 2, FullName = "Admin Dos", Email = "admin2@ibr.com.pe", LastSyncAt = stamp });

        _dbContext.AppUsers.AddRange(
            new AppUser
            {
                UserId = 1,
                EmployeeId = 10,
                EmailCorporativo = "fabrizio.diaz@ibr.com.pe",
                IsActive = true,
                CanImpersonate = true,
                CreatedAt = stamp,
                UpdatedAt = stamp
            },
            new AppUser
            {
                UserId = 2,
                EmployeeId = 20,
                EmailCorporativo = "erick.escalante@ibr.com.pe",
                IsActive = true,
                CanImpersonate = false,
                CreatedAt = stamp,
                UpdatedAt = stamp
            },
            new AppUser
            {
                UserId = 3,
                EmployeeId = 40,
                EmailCorporativo = "admin2@ibr.com.pe",
                IsActive = true,
                CanImpersonate = true,
                CreatedAt = stamp,
                UpdatedAt = stamp
            });

        await _dbContext.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Session_expires_after_thirty_minutes_and_closes_the_log()
    {
        var started = await CreateService().StartAsync(adminUserId: 1, employeeId: 20);
        Assert.True(started.Success);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime.AddMinutes(30), started.ExpiresAtUtc);
        Assert.Equal(0, started.Renewals);

        _clock.Advance(TimeSpan.FromMinutes(30));

        var state = await CreateService().ValidateSessionAsync(1, started.LogId, 20);

        Assert.False(state.IsActive);
        var log = await _dbContext.ImpersonationLogs.AsNoTracking().SingleAsync();
        Assert.NotNull(log.EndedAt);
        Assert.Equal(ImpersonationCloseReasons.Expired, log.CloseReason);
    }

    [Fact]
    public async Task Renewals_extend_the_window_until_the_ninety_minute_cap()
    {
        var started = await CreateService().StartAsync(adminUserId: 1, employeeId: 20);

        _clock.Advance(TimeSpan.FromMinutes(20));
        var first = await CreateService().RenewAsync(1, started.LogId, 20);
        Assert.True(first.Success);
        Assert.Equal(1, first.Renewals);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime.AddMinutes(40), first.ExpiresAtUtc);

        _clock.Advance(TimeSpan.FromMinutes(20));
        var second = await CreateService().RenewAsync(1, started.LogId, 20);
        Assert.True(second.Success);
        Assert.Equal(2, second.Renewals);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime.AddMinutes(50), second.ExpiresAtUtc);

        _clock.Advance(TimeSpan.FromMinutes(50));
        var third = await CreateService().RenewAsync(1, started.LogId, 20);
        Assert.False(third.Success);
        Assert.True(third.Expired);

        var log = await _dbContext.ImpersonationLogs.AsNoTracking().SingleAsync();
        Assert.Equal(ImpersonationCloseReasons.Expired, log.CloseReason);
    }

    [Fact]
    public async Task Renewal_after_the_absolute_cap_closes_the_log_as_expired()
    {
        var started = await CreateService().StartAsync(adminUserId: 1, employeeId: 20);

        _clock.Advance(TimeSpan.FromMinutes(90));

        var result = await CreateService().RenewAsync(1, started.LogId, 20);

        Assert.False(result.Success);
        Assert.True(result.Expired);

        var log = await _dbContext.ImpersonationLogs.AsNoTracking().SingleAsync();
        Assert.NotNull(log.EndedAt);
        Assert.Equal(ImpersonationCloseReasons.Expired, log.CloseReason);
    }

    [Fact]
    public async Task Cannot_impersonate_another_account_that_can_impersonate()
    {
        var result = await CreateService().StartAsync(adminUserId: 1, employeeId: 40);

        Assert.False(result.Success);
        Assert.Contains("No se puede suplantar", result.Error);
        Assert.Empty(_dbContext.ImpersonationLogs);
    }

    [Fact]
    public async Task Starting_a_new_impersonation_closes_the_previous_open_log()
    {
        var first = await CreateService().StartAsync(adminUserId: 1, employeeId: 20);
        var second = await CreateService().StartAsync(adminUserId: 1, employeeId: 20);

        var logs = await _dbContext.ImpersonationLogs
            .AsNoTracking()
            .OrderBy(log => log.ImpersonationId)
            .ToListAsync();

        Assert.Equal(2, logs.Count);
        Assert.Equal(first.LogId, logs[0].ImpersonationId);
        Assert.NotNull(logs[0].EndedAt);
        Assert.Equal(ImpersonationCloseReasons.Expired, logs[0].CloseReason);
        Assert.Null(logs[1].EndedAt);
        Assert.True(second.Success);
    }

    [Fact]
    public async Task Manual_stop_closes_the_log_with_the_manual_reason()
    {
        var started = await CreateService().StartAsync(adminUserId: 1, employeeId: 20);

        await CreateService().EndAsync(started.LogId);

        var log = await _dbContext.ImpersonationLogs.AsNoTracking().SingleAsync();
        Assert.NotNull(log.EndedAt);
        Assert.Equal(ImpersonationCloseReasons.Manual, log.CloseReason);
    }

    [Fact]
    public async Task Admin_can_impersonate_and_the_audit_row_is_written()
    {
        var result = await CreateService().StartAsync(adminUserId: 1, employeeId: 20);

        Assert.True(result.Success);
        Assert.Equal(20, result.EmployeeId);
        Assert.Equal("Erick Escalante", result.EmployeeName);

        var log = await _dbContext.ImpersonationLogs.AsNoTracking().SingleAsync();
        Assert.Equal(1, log.AdminUserId);
        Assert.Equal(20, log.ImpersonatedEmployeeId);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, log.StartedAt);
        Assert.Null(log.EndedAt);
        Assert.Equal(log.ImpersonationId, result.LogId);
    }

    [Fact]
    public async Task Account_without_the_flag_cannot_impersonate()
    {
        var result = await CreateService().StartAsync(adminUserId: 2, employeeId: 10);

        Assert.False(result.Success);
        Assert.Contains("permiso", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_dbContext.ImpersonationLogs);
    }

    [Fact]
    public async Task Admin_cannot_impersonate_themselves()
    {
        var result = await CreateService().StartAsync(adminUserId: 1, employeeId: 10);

        Assert.False(result.Success);
        Assert.Empty(_dbContext.ImpersonationLogs);
    }

    [Fact]
    public async Task Employee_from_another_company_is_rejected()
    {
        var result = await CreateService().StartAsync(adminUserId: 1, employeeId: 30);

        Assert.False(result.Success);
        Assert.Empty(_dbContext.ImpersonationLogs);
    }

    [Fact]
    public async Task Ending_the_impersonation_closes_the_audit_row()
    {
        var service = CreateService();
        var started = await service.StartAsync(adminUserId: 1, employeeId: 20);

        _clock.Advance(TimeSpan.FromMinutes(30));
        await service.EndAsync(started.LogId);

        var log = await _dbContext.ImpersonationLogs.AsNoTracking().SingleAsync();
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, log.EndedAt);
    }

    [Fact]
    public async Task Search_filters_by_name_or_email()
    {
        var service = CreateService();

        var byName = await service.SearchAsync("Erick");
        var byEmail = await service.SearchAsync("erick.escalante");

        Assert.Single(byName);
        Assert.Equal(20, byName[0].EmployeeId);
        Assert.Single(byEmail);
        Assert.Equal(20, byEmail[0].EmployeeId);
        Assert.DoesNotContain(byName, employee => employee.EmployeeId == 30);
    }

    [Fact]
    public async Task Search_never_returns_more_than_twenty_rows()
    {
        var stamp = _clock.GetUtcNow().UtcDateTime;

        for (var i = 1; i <= 25; i++)
        {
            _dbContext.Employees.Add(new Employee
            {
                EmployeeId = 100 + i,
                CompanyId = 2,
                FullName = $"Prueba Limite {i:00}",
                Email = $"limite{i:00}@ibr.com.pe",
                LastSyncAt = stamp
            });
        }

        await _dbContext.SaveChangesAsync();

        var results = await CreateService().SearchAsync("Prueba Limite");

        Assert.Equal(20, results.Count);
        Assert.Equal("Prueba Limite 01", results[0].FullName);
        Assert.Equal("Prueba Limite 20", results[^1].FullName);
    }

    private ImpersonationService CreateService() => new(
        new TestDbContextFactory(_options),
        new Ibr.Infrastructure.Auth.AppUserDirectory(new TestDbContextFactory(_options)),
        Options.Create(new SecurityOptions()),
        _clock,
        NullLogger<ImpersonationService>.Instance);

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
    }
}
