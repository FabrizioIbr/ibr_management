using Ibr.Application.Maestros;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Auth;
using Ibr.Infrastructure.Maestros;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace Ibr.Tests;

public sealed class MaestrosServiceTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private IbrDbContext _dbContext = null!;
    private MaestrosService _service = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.Now);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _dbContext = new IbrDbContext(options);
        await _dbContext.Database.EnsureCreatedAsync();

        _dbContext.Roles.AddRange(
            new Role { RoleId = 1, RoleName = "System_Admin" },
            new Role { RoleId = 2, RoleName = "Reader" });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var services = new ServiceCollection()
            .AddSingleton<Ibr.Application.Auth.IPasswordPolicy, PasswordPolicy>()
            .AddSingleton(TimeProvider.System)
            .BuildServiceProvider();
        _service = new MaestrosService(
            new TestDbContextFactory(options),
            services,
            new MemoryCache(new MemoryCacheOptions()));
    }

    public async Task DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public void Portal_form_uses_tabs_and_keeps_users_in_their_own_section()
    {
        var schema = _service.FindCatalog("portales")!;

        Assert.True(schema.TabbedForm);
        var users = schema.Fields.Single(field => field.Name == "Users");
        Assert.Equal("Usuarios con acceso", users.Section);
        Assert.True(users.ShowInForm);
    }

    [Fact]
    public void Every_registered_catalog_builds_its_schema()
    {
        var catalogs = _service.GetCatalogs();

        Assert.NotEmpty(catalogs);
        Assert.Equal(catalogs.Count, catalogs.Select(catalog => catalog.Slug).Distinct().Count());
        Assert.DoesNotContain(catalogs, catalog => catalog.Slug is "usuarios" or "posiciones");
    }

    [Theory]
    [InlineData("empresas")]
    [InlineData("areas")]
    [InlineData("cargos")]
    [InlineData("empleados")]
    public void Buk_catalogs_are_marked_as_read_only(string slug)
    {
        Assert.True(_service.FindCatalog(slug)!.SyncedFromBuk);
    }

    [Theory]
    [InlineData("empresas")]
    [InlineData("areas")]
    [InlineData("cargos")]
    public async Task Save_rejects_manual_writes_to_buk_catalogs(string slug)
    {
        var result = await _service.SaveAsync(slug, new Dictionary<string, object?>());

        Assert.False(result.Succeeded);
        Assert.Contains("Buk", result.Error);
    }

    [Fact]
    public void Catalogs_no_longer_expose_a_password_field()
    {
        var schema = _service.FindCatalog("usuarios-app");

        Assert.NotNull(schema);
        Assert.DoesNotContain(schema!.Fields, field => field.Kind == FieldKind.Password);
    }

    [Fact]
    public async Task Save_reports_duplicate_unique_values()
    {
        var result = await _service.SaveAsync(
            "roles",
            new Dictionary<string, object?> { [nameof(Role.RoleName)] = "Reader" });

        Assert.False(result.Succeeded);
        Assert.Contains("Ya existe", result.Error);
    }

    [Fact]
    public async Task Save_employee_rejects_internal_boss_that_closes_a_cycle()
    {
        _dbContext.Companies.Add(new Company { CompanyId = 2, Name = "IBR Peru", IsActive = true });
        _dbContext.Employees.AddRange(
            new Employee { EmployeeId = 1, CompanyId = 2, FullName = "Erick", Email = "erick@example.test", Status = "activo" },
            new Employee { EmployeeId = 2, CompanyId = 2, FullName = "A", Email = "a@example.test", Status = "activo", BossId = 1 },
            new Employee { EmployeeId = 3, CompanyId = 2, FullName = "B", Email = "b@example.test", Status = "activo", BossId = 1, BossIdMap = 2 });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var result = await _service.SaveAsync("empleados", new Dictionary<string, object?>
        {
            [nameof(Employee.EmployeeId)] = 2,
            [nameof(Employee.CompanyId)] = 2,
            [nameof(Employee.FullName)] = "A",
            [nameof(Employee.Email)] = "a@example.test",
            [nameof(Employee.BossIdMap)] = 3
        });

        Assert.False(result.Succeeded);
        Assert.Contains("ciclo", result.Error);
    }

    [Fact]
    public async Task Save_endpoint_toggles_status_without_touching_json_options()
    {
        var connection = new IntegrationConnection
        {
            ConnectionName = "Internal",
            Provider = IntegrationProvider.Internal,
            BaseUrl = "internal://local",
            AuthType = IntegrationAuthType.None,
            SecretKey = "Integrations:Internal:Secret",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };
        _dbContext.IntegrationConnections.Add(connection);
        await _dbContext.SaveChangesAsync();

        var endpoint = new IntegrationEndpoint
        {
            ConnectionId = connection.ConnectionId,
            Code = "indicators-snapshot",
            Path = "/snapshots",
            CronExpression = "0 5 * * *",
            TimeZoneId = "America/Lima",
            AllowManualRun = true,
            PageSize = 1,
            SettingsJson = null,
            IsEnabled = false,
            CreatedAt = DateTime.UtcNow
        };
        _dbContext.IntegrationEndpoints.Add(endpoint);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var row = Assert.Single(await _service.GetRecordsAsync("endpoints"));
        row[nameof(IntegrationEndpoint.IsEnabled)] = true;

        var result = await _service.SaveAsync("endpoints", row);

        Assert.True(result.Succeeded, result.Error);
        _dbContext.ChangeTracker.Clear();
        var saved = await _dbContext.IntegrationEndpoints.AsNoTracking()
            .SingleAsync(candidate => candidate.EndpointId == endpoint.EndpointId);
        Assert.True(saved.IsEnabled);
        Assert.Null(saved.SettingsJson);
    }

    [Fact]
    public void Employee_schema_exposes_read_only_policy_status_field()
    {
        var schema = _service.FindCatalog("empleados")!;

        var status = schema.Fields.Single(field => field.Name == "PoliticaVacacionalEstado");
        Assert.True(status.ShowInGrid);
        Assert.False(status.ShowInForm);
        Assert.Equal("Datos contractuales", status.Section);
    }

    [Fact]
    public async Task Employee_records_distinguish_confirmed_policy_from_unverified_value()
    {
        _dbContext.Companies.Add(new Company { CompanyId = 1, Name = "IBR", IsActive = true });
        _dbContext.Employees.AddRange(
            new Employee
            {
                EmployeeId = 10,
                CompanyId = 1,
                FullName = "Parcial Confirmado",
                Email = "parcial@example.test",
                DiasVacacionesAnuales = 6m,
                HireDate = new DateOnly(2026, 1, 1),
            },
            new Employee
            {
                EmployeeId = 11,
                CompanyId = 1,
                FullName = "Heredado Sin Evidencia",
                Email = "heredado@example.test",
                DiasVacacionesAnuales = 30m,
                HireDate = new DateOnly(2020, 1, 1),
            });
        _dbContext.VacationDefinitions.Add(new VacationDefinition
        {
            DefinitionId = 12,
            Code = "tiempo_parcial_ibr_peru_s_a",
            Name = "Tiempo parcial IBR PERU S.A.",
        });
        _dbContext.PeriodosApiBuk.Add(new VacationApiBuk
        {
            EmployeeId = 10,
            VacationDefinitionId = 12,
            PeriodStartDate = new DateOnly(2026, 1, 1),
            EarnedDays = 0m,
            IsProportional = true,
        });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var records = await _service.GetRecordsAsync("empleados");

        var confirmed = Assert.Single(records, row => (int)row["EmployeeId"]! == 10);
        var inherited = Assert.Single(records, row => (int)row["EmployeeId"]! == 11);
        Assert.Contains("Confirmada", (string)confirmed["PoliticaVacacionalEstado"]!);
        Assert.Contains("6", (string)confirmed["PoliticaVacacionalEstado"]!);
        Assert.Contains("Heredada sin verificar", (string)inherited["PoliticaVacacionalEstado"]!);
    }

    [Fact]
    public async Task Manual_save_cannot_override_the_policy_derived_annual_days()
    {
        _dbContext.Companies.Add(new Company { CompanyId = 1, Name = "IBR", IsActive = true });
        _dbContext.Employees.Add(new Employee
        {
            EmployeeId = 10,
            CompanyId = 1,
            FullName = "Parcial Confirmado",
            Email = "parcial@example.test",
            DiasVacacionesAnuales = 6m,
            HireDate = new DateOnly(2026, 1, 1),
        });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var row = Assert.Single(await _service.GetRecordsAsync("empleados"));
        row[nameof(Employee.DiasVacacionesAnuales)] = 99m;
        row[nameof(Employee.BossIdMap)] = null;

        var result = await _service.SaveAsync("empleados", row);

        Assert.True(result.Succeeded, result.Error);
        _dbContext.ChangeTracker.Clear();
        var saved = await _dbContext.Employees.AsNoTracking().SingleAsync(employee => employee.EmployeeId == 10);
        Assert.Equal(6m, saved.DiasVacacionesAnuales);
    }
}
