using Ibr.Infrastructure.Buk;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class BukSyncServiceTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private FakeBukApiClient _client = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();

        _options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .Options;

        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", CreatedAt = DateTime.Now, UpdatedAt = DateTime.Now });
        await db.SaveChangesAsync();

        _client = new FakeBukApiClient();
    }

    public async Task DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task SyncAsync_upserts_areas_cargos_and_links()
    {
        var service = CreateService();

        var result = await service.SyncAsync(connectionId: 1);

        Assert.Equal(3, result.Areas);
        Assert.Equal(2, result.Cargos);
        Assert.Equal(3, result.CargoAreas);
        Assert.Equal(2, result.EmployeesRead);
        Assert.Equal(1, result.EmployeesSaved);
        Assert.Equal(1, result.NewUsers);

        await using var db = new IbrDbContext(_options);
        var areas = await db.Areas.OrderBy(area => area.AreaId).ToListAsync();
        Assert.Equal("División", areas[0].Name);
        Assert.Null(areas[0].ParentAreaId);
        Assert.Equal(1, areas[1].ParentAreaId);
        Assert.Equal("Gerencia", areas[1].DepartmentName);
        Assert.Equal(2, areas[2].ParentAreaId);

        var cargo = await db.Cargos.SingleAsync(item => item.CargoId == 10);
        Assert.Equal("Desarrollador", cargo.Name);
        Assert.Equal("Tecnología", cargo.RoleFamilyName);
        Assert.Equal(3, (await db.Employees.SingleAsync()).AreaId);

        var links = await db.Set<Dictionary<string, object>>("CargoArea").ToListAsync();
        Assert.Equal(3, links.Count);
    }

    [Fact]
    public async Task SyncAsync_is_idempotent_and_updates_existing_rows()
    {
        var service = CreateService();
        await service.SyncAsync(connectionId: 1);

        _client.Areas[1].Name = "Gerencia Nueva";
        _client.Cargos[0].Name = "Desarrollador Senior";
        _client.Employees[0].FullName = "Boris Abad Actualizado";

        var second = await service.SyncAsync(connectionId: 1);

        Assert.Equal(3, second.Areas);
        Assert.Equal(2, second.Cargos);
        Assert.Equal(1, second.EmployeesSaved);
        Assert.Equal(0, second.NewUsers);
        await using var db = new IbrDbContext(_options);
        Assert.Equal("Gerencia Nueva", (await db.Areas.SingleAsync(area => area.AreaId == 2)).Name);
        Assert.Equal("Desarrollador Senior", (await db.Cargos.SingleAsync(cargo => cargo.CargoId == 10)).Name);
        Assert.Equal("Boris Abad Actualizado", (await db.Employees.SingleAsync()).FullName);
        Assert.Equal(3, await db.Areas.CountAsync());
        Assert.Equal(2, await db.Cargos.CountAsync());
        Assert.Equal(3, await db.Set<Dictionary<string, object>>("CargoArea").CountAsync());
        Assert.Equal(1, await db.AppUsers.CountAsync());
    }

    [Fact]
    public async Task SyncAsync_passes_the_connection_of_the_endpoint_to_the_api_client()
    {
        var service = CreateService();

        await service.SyncAsync(connectionId: 42);

        // El cliente nunca ve un token: recibe la conexión y la fábrica resuelve su credencial.
        Assert.Equal(42, _client.ReceivedConnectionId);
    }

    [Fact]
    public async Task SyncAsync_deactivates_after_three_consecutive_misses()
    {
        // Adriana: activa en la BD pero ya no aparece en employees/active de Buk (cesó).
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 15336,
                CompanyId = 2,
                FullName = "Adriana Rengifo Mera",
                Email = "adriana@example.test",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        // Nómina mínima: el breaker porcentual se desactiva para probar el umbral de 3 corridas.
        var service = CreateService(maxMissingRatio: 1.0);

        var first = await service.SyncAsync(connectionId: 1);
        var second = await service.SyncAsync(connectionId: 1);
        var third = await service.SyncAsync(connectionId: 1);

        Assert.Equal(0, first.EmployeesDeactivated);
        Assert.Equal(1, first.EmployeesMissingPending);
        Assert.Equal(0, second.EmployeesDeactivated);
        Assert.Equal(1, third.EmployeesDeactivated);

        await using var db = new IbrDbContext(_options);
        var adriana = await db.Employees.SingleAsync(employee => employee.EmployeeId == 15336);
        Assert.Equal("inactivo", adriana.Status);
        Assert.Equal(3, adriana.MissingSyncs);
        Assert.Equal(new DateOnly(2026, 6, 15), adriana.FechaCese);
    }

    [Fact]
    public async Task SyncAsync_resets_the_missing_counter_when_the_link_reappears()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 100,
                PersonId = 200,
                CompanyId = 2,
                FullName = "Boris Abad",
                Email = "boris@example.test",
                Status = "activo",
                MissingSyncs = 2,
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var boris = await db.Employees.SingleAsync(employee => employee.EmployeeId == 100);
        Assert.Equal(0, boris.MissingSyncs);
        Assert.Equal("active", boris.Status);
    }

    [Fact]
    public async Task SyncAsync_reconciles_a_new_link_of_the_same_person_and_inactivates_the_previous_one()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 900,
                PersonId = 200,
                CompanyId = 2,
                FullName = "Boris Abad",
                Email = "boris@example.test",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        // El mismo PersonID (200) llega con un EmployeeID nuevo.
        _client.Employees[0].Id = 901;
        _client.Employees[0].CurrentJob!.Boss = null;

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.PersonLinksReconciled);

        await using var db = new IbrDbContext(_options);
        var previous = await db.Employees.SingleAsync(employee => employee.EmployeeId == 900);
        Assert.Equal("inactivo", previous.Status);
        Assert.NotNull(previous.FechaCese);

        var current = await db.Employees.SingleAsync(employee => employee.EmployeeId == 901);
        Assert.Equal("active", current.Status);
        Assert.Equal(200, current.PersonId);
    }

    [Fact]
    public async Task SyncAsync_does_not_change_more_than_the_missing_ratio()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            for (var id = 1000; id < 1040; id++)
            {
                seed.Employees.Add(new Employee
                {
                    EmployeeId = id,
                    CompanyId = 2,
                    FullName = $"Empleado {id}",
                    Email = $"empleado{id}@example.test",
                    Status = "activo",
                    LastSyncAt = DateTime.Now
                });
            }

            await seed.SaveChangesAsync();
        }

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.True(result.MissingDeactivationSkipped);
        Assert.Equal(0, result.EmployeesDeactivated);

        await using var db = new IbrDbContext(_options);
        Assert.Equal(40, await db.Employees.CountAsync(employee =>
            employee.EmployeeId >= 1000 && employee.Status == "activo"));
        Assert.Equal(0, await db.Employees.CountAsync(employee =>
            employee.EmployeeId >= 1000 && employee.MissingSyncs > 0));

        var log = await db.SyncBukLogs.OrderByDescending(item => item.SyncBukLogId).FirstAsync();
        Assert.Equal(SyncBukStatus.Aborted, log.Status);
        Assert.Contains("Circuit breaker", log.Detail);
    }

    [Fact]
    public async Task SyncAsync_keeps_the_local_hire_date_and_alerts_when_buk_changes_it()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 100,
                PersonId = 200,
                CompanyId = 2,
                FullName = "Boris Abad",
                Email = "boris@example.test",
                HireDate = new DateOnly(2021, 11, 9),
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        _client.Employees[0].ActiveSince = "2024-01-01";

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.HireDateAnomalies);

        await using var db = new IbrDbContext(_options);
        var boris = await db.Employees.SingleAsync(employee => employee.EmployeeId == 100);
        Assert.Equal(new DateOnly(2021, 11, 9), boris.HireDate);

        var log = await db.SyncBukLogs.OrderByDescending(item => item.SyncBukLogId).FirstAsync();
        Assert.Equal(SyncBukStatus.Completed, log.Status);
        Assert.Contains("HireDate", log.Detail);
        Assert.Equal(1, log.Alerts);
        Assert.NotNull(log.FinishedAt);
    }

    [Fact]
    public async Task SyncAsync_does_not_deactivate_when_buk_returns_no_active_employees()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 15336,
                CompanyId = 2,
                FullName = "Adriana Rengifo Mera",
                Email = "adriana@example.test",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        var service = CreateService();
        _client.Employees.Clear();

        var result = await service.SyncAsync(connectionId: 1);

        Assert.Equal(0, result.EmployeesDeactivated);

        await using var db = new IbrDbContext(_options);
        Assert.Equal("activo", (await db.Employees.SingleAsync(employee => employee.EmployeeId == 15336)).Status);
    }

    [Fact]
    public async Task SyncAsync_continues_when_creating_a_user_violates_the_corporate_email_unique()
    {
        // Segundo empleado de IBR en la misma pasada: el sync debe crear su usuario aunque el alta
        // del primero falle por el UNIQUE de EmailCorporativo.
        _client.Employees.Add(new BukEmployee
        {
            Id = 102,
            PersonId = 202,
            FullName = "Ana Torres",
            Email = "ana@example.test",
            ActiveSince = "2022-01-01",
            Status = "active",
            CurrentJob = new BukEmployeeJob { CompanyId = 2 }
        });

        var failingOptions = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(new FailingUserInsertInterceptor("boris@example.test"))
            .Options;

        var result = await CreateService(failingOptions).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.NewUsers);

        await using var db = new IbrDbContext(_options);
        Assert.True(await db.AppUsers.AnyAsync(user => user.EmailCorporativo == "ana@example.test"));
        Assert.False(await db.AppUsers.AnyAsync(user => user.EmailCorporativo == "boris@example.test"));
    }

    private BukSyncService CreateService(
        DbContextOptions<IbrDbContext>? options = null,
        double maxMissingRatio = 0.05) => new(
        new TestDbContextFactory(options ?? _options),
        _client,
        Options.Create(new BukOptions { CompanyId = 2, MaxMissingRatio = maxMissingRatio }),
        NullLogger<BukSyncService>.Instance,
        new FixedClock(new DateTimeOffset(2026, 6, 15, 17, 0, 0, TimeSpan.Zero)));

    private sealed class FailingUserInsertInterceptor(string email) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var conflict = eventData.Context?.ChangeTracker.Entries<AppUser>()
                .Any(entry => entry.State == EntityState.Added
                    && string.Equals(entry.Entity.EmailCorporativo, email, StringComparison.OrdinalIgnoreCase)) == true;

            if (conflict)
            {
                throw new DbUpdateException(
                    "Conflicto simulado de UX_Usuarios_EmailCorporativo.",
                    new InvalidOperationException("UNIQUE constraint failed: Usuarios.EmailCorporativo"));
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class FakeBukApiClient : IBukApiClient
    {
        public int? ReceivedConnectionId { get; private set; }

        public List<BukArea> Areas { get; } =
        [
            new() { Id = 1, Name = "División", Status = "active" },
            new() { Id = 2, Name = "Gerencia", Status = "active", ParentArea = new BukAreaParent { Id = 1 }, FirstLevelId = 1, FirstLevelName = "División", SecondLevelId = 2, SecondLevelName = "Gerencia" },
            new() { Id = 3, Name = "Equipo", Status = "active", ParentArea = new BukAreaParent { Id = 2 }, FirstLevelId = 1, FirstLevelName = "División", SecondLevelId = 2, SecondLevelName = "Gerencia" }
        ];

        public List<BukCargo> Cargos { get; } =
        [
            new() { Id = 10, Code = "dev", Name = "Desarrollador", RoleFamily = new BukRoleFamily { Id = 5, Name = "Tecnología" }, AreaIds = [2, 3] },
            new() { Id = 11, Code = "pm", Name = "Project Manager", RoleFamily = new BukRoleFamily { Id = 5, Name = "Tecnología" }, AreaIds = [3] }
        ];

        public List<BukEmployee> Employees { get; } =
        [
            new()
            {
                Id = 100,
                PersonId = 200,
                FirstName = "Boris",
                Surname = "Abad",
                FullName = "Boris Abad",
                Email = "boris@example.test",
                ActiveSince = "2021-11-09",
                Status = "active",
                CurrentJob = new BukEmployeeJob
                {
                    CompanyId = 2,
                    AreaId = 2,
                    MainAreaId = 3,
                    Role = new BukEmployeeRole { Id = 10 },
                    Boss = new BukEmployeeBoss { Id = 100 }
                }
            },
            new()
            {
                Id = 101,
                FullName = "Fuera de IBR",
                Email = "otro@example.test",
                CurrentJob = new BukEmployeeJob { CompanyId = 3 }
            }
        ];

        public Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken)
        {
            ReceivedConnectionId = connectionId;
            return Task.FromResult<IReadOnlyList<BukArea>>(Areas);
        }

        public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken)
        {
            ReceivedConnectionId = connectionId;
            return Task.FromResult<IReadOnlyList<BukCargo>>(Cargos);
        }

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken)
        {
            ReceivedConnectionId = connectionId;
            return Task.FromResult<IReadOnlyList<BukEmployee>>(Employees);
        }

        public Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken)
        {
            ReceivedConnectionId = connectionId;
            return Task.FromResult(Employees.SingleOrDefault(employee => employee.Id == employeeId));
        }

        public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEarnedVacation>>([]);

        public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukVacationRequest>>([]);

        public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukCompany>>([]);

        public Task<BukVacationsAvailable?> GetAvailableVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult<BukVacationsAvailable?>(null);

        public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukVacationDefinition>>([]);
    }
}
