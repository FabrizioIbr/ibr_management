using Ibr.Application.Auth;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Auth;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class AppUserDirectoryTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private IbrDbContext _dbContext = null!;
    private DbContextOptions<IbrDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        // Usuarios_Roles.AssignedAt tiene DEFAULT (getdate()), función de SQL Server.
        _connection.CreateFunction("getdate", () => DateTime.Now);

        _options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new IbrDbContext(_options);
        await _dbContext.Database.EnsureCreatedAsync();

        var stamp = new DateTime(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);
        _dbContext.Companies.Add(new Company
        {
            CompanyId = 2, Name = "IBR Perú", IsActive = true, CreatedAt = stamp, UpdatedAt = stamp
        });

        _dbContext.Employees.AddRange(
            // Persona 500 con dos vínculos (el viejo, 10, y el re-creado, 11).
            Employee(10, personId: 500, stamp),
            Employee(11, personId: 500, stamp),
            // Persona 600 con un solo vínculo, cuenta inactiva.
            Employee(12, personId: 600, stamp),
            // Sin PersonID: solo se puede resolver por vínculo exacto.
            Employee(20, personId: null, stamp),
            Employee(21, personId: 700, stamp),
            // Persona 800 con dos vínculos y dos cuentas (dato inconsistente).
            Employee(30, personId: 800, stamp),
            Employee(31, personId: 800, stamp),
            Employee(32, personId: 800, stamp),
            // Persona 900 sin ninguna cuenta.
            Employee(40, personId: 900, stamp));

        var collaborator = new Role { RoleId = 3, RoleName = "Collaborator" };
        _dbContext.AppUsers.AddRange(
            new AppUser
            {
                UserId = 1, EmployeeId = 10, EmailCorporativo = "persona500@ibr.com.pe",
                IsActive = true, CanImpersonate = true, Roles = [collaborator],
                CreatedAt = stamp, UpdatedAt = stamp
            },
            new AppUser
            {
                UserId = 2, EmployeeId = 12, EmailCorporativo = "inactivo@ibr.com.pe",
                IsActive = false, CreatedAt = stamp, UpdatedAt = stamp
            },
            new AppUser
            {
                UserId = 3, EmployeeId = 20, EmailCorporativo = "sinpersona@ibr.com.pe",
                IsActive = true, CreatedAt = stamp, UpdatedAt = stamp
            },
            new AppUser
            {
                UserId = 4, EmployeeId = 30, EmailCorporativo = "persona800-a@ibr.com.pe",
                IsActive = true, CreatedAt = stamp, UpdatedAt = stamp
            },
            new AppUser
            {
                UserId = 5, EmployeeId = 31, EmailCorporativo = "persona800-b@ibr.com.pe",
                IsActive = true, CreatedAt = stamp, UpdatedAt = stamp
            });

        await _dbContext.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Resolves_the_account_of_the_exact_link()
    {
        var resolved = await CreateDirectory().ResolveByEmployeeAsync(10);

        Assert.NotNull(resolved);
        Assert.Equal(1, resolved.UserId);
        Assert.Equal(10, resolved.EmployeeId);
        Assert.Equal(500, resolved.PersonId);
        Assert.True(resolved.IsActive);
        Assert.True(resolved.CanImpersonate);
        Assert.Equal(AppUserResolution.Exact, resolved.Resolution);
        Assert.Equal(["Collaborator"], resolved.Roles);
    }

    [Fact]
    public async Task Resolves_by_person_when_the_link_was_recreated_with_a_new_id()
    {
        var resolved = await CreateDirectory().ResolveByEmployeeAsync(11);

        Assert.NotNull(resolved);
        Assert.Equal(1, resolved.UserId);
        Assert.Equal(10, resolved.EmployeeId);
        Assert.Equal(500, resolved.PersonId);
        Assert.Equal(AppUserResolution.SamePerson, resolved.Resolution);
    }

    [Fact]
    public async Task Exact_link_wins_over_another_link_of_the_same_person()
    {
        var stamp = new DateTime(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);
        _dbContext.AppUsers.Add(new AppUser
        {
            UserId = 6, EmployeeId = 11, EmailCorporativo = "persona500-2@ibr.com.pe",
            IsActive = true, CreatedAt = stamp, UpdatedAt = stamp
        });
        await _dbContext.SaveChangesAsync();

        var resolved = await CreateDirectory().ResolveByEmployeeAsync(11);

        Assert.NotNull(resolved);
        Assert.Equal(6, resolved.UserId);
    }

    [Fact]
    public async Task Two_accounts_for_the_same_person_are_not_guessed()
    {
        var resolved = await CreateDirectory().ResolveByEmployeeAsync(32);

        Assert.Null(resolved);
    }

    [Fact]
    public async Task Inactive_account_is_denied_by_default_and_flaggeable_on_demand()
    {
        Assert.Null(await CreateDirectory().ResolveByEmployeeAsync(12));

        var resolved = await CreateDirectory().ResolveByEmployeeAsync(12, includeInactive: true);

        Assert.NotNull(resolved);
        Assert.Equal(2, resolved.UserId);
        Assert.False(resolved.IsActive);
        Assert.Equal(AppUserResolution.Inactive, resolved.Resolution);
    }

    [Fact]
    public async Task Employee_without_account_and_without_person_match_returns_null()
    {
        Assert.Null(await CreateDirectory().ResolveByEmployeeAsync(40));
    }

    [Fact]
    public async Task Employee_without_person_id_only_matches_its_own_link()
    {
        Assert.Null(await CreateDirectory().ResolveByEmployeeAsync(21));

        var resolved = await CreateDirectory().ResolveByEmployeeAsync(20);
        Assert.NotNull(resolved);
        Assert.Equal(3, resolved.UserId);
    }

    [Fact]
    public async Task Unknown_employee_returns_null()
    {
        Assert.Null(await CreateDirectory().ResolveByEmployeeAsync(999));
        Assert.Null(await CreateDirectory().ResolveByEmployeeAsync(0));
    }

    private AppUserDirectory CreateDirectory() => new(new TestDbContextFactory(_options));

    private static Employee Employee(int employeeId, int? personId, DateTime stamp) => new()
    {
        EmployeeId = employeeId,
        PersonId = personId,
        CompanyId = 2,
        FullName = $"Empleado {employeeId}",
        Email = $"empleado{employeeId}@ibr.com.pe",
        Status = "activo",
        LastSyncAt = stamp
    };
}
