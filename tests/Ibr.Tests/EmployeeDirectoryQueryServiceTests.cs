using System.Data.Common;
using Ibr.Application.Auth;
using Ibr.Application.Maestros;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Maestros;
using Ibr.Infrastructure.Persistence;
using Ibr.Web.Components.Portals.GestionMaestros;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Ibr.Tests;

public sealed class EmployeeDirectoryQueryServiceTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private readonly QueryCounter _queryCounter = new();

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => new DateTime(2026, 12, 16));
        _options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(_queryCounter)
            .Options;

        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.AddRange(
            new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true },
            new Company { CompanyId = 3, Name = "Ibr Servicios", IsActive = true });
        db.Areas.AddRange(
            new Area { AreaId = 10, Name = "Administración", DepartmentName = "Finanzas" },
            new Area { AreaId = 11, Name = "Operaciones", DepartmentName = "Operaciones" });
        db.Cargos.AddRange(
            new Cargo { CargoId = 20, Name = "Analista de cuentas" },
            new Cargo { CargoId = 21, Name = "Coordinador" });
        var profileEmployee = Employee(101, "Ana María Torres", 2, "activo", 10, 20, 900,
            new DateOnly(2024, 2, 1), "70123456", "ana.torres@ibr.pe", "Ventas");
        profileEmployee.TipoContrato = "Indeterminado";
        profileEmployee.RegimenLaboral = "General";
        profileEmployee.JornadaHorasSemana = 48;
        profileEmployee.DiasLaboralesSemana = 6;
        profileEmployee.DiasVacacionesAnuales = 30m;
        profileEmployee.SaldoActualBuk = 12.5m;
        profileEmployee.SaldosBukSyncAt = new DateTime(2026, 12, 15, 20, 30, 0, DateTimeKind.Utc);
        db.Employees.AddRange(
            Employee(900, "Lucía Ramos", 2, "activo", null, null, null, new DateOnly(2020, 1, 1)),
            profileEmployee,
            Employee(102, "Bruno Salas", 2, "cesado", 11, 21, 900, new DateOnly(2021, 8, 15)),
            Employee(103, "Carla Pinto", 3, "activo", 10, 20, 900, new DateOnly(2025, 1, 1)));
        for (var id = 104; id <= 114; id++)
            db.Employees.Add(Employee(id, $"Colaborador {id}", 2, "activo", 10, 20, 900, new DateOnly(2022, 1, 1)));
        db.VacationMovements.AddRange(
            new VacationMovement
            {
                Id = 501, EmployeeId = 101, Type = VacationMovementType.Goce, Bag = VacationMovementBag.Legales,
                Period = "2024-2025", Date = new DateOnly(2026, 11, 3), Days = -2m,
                ReferenceType = VacationMovementReference.Solicitud, ReferenceId = 7001,
                State = VacationMovementState.Vigente, CreatedAt = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc)
            },
            new VacationMovement
            {
                Id = 502, EmployeeId = 101, Type = VacationMovementType.Goce, Bag = VacationMovementBag.Legales,
                Period = "2024-2025", Date = new DateOnly(2026, 11, 3), Days = 2m,
                ReferenceType = VacationMovementReference.Solicitud, ReferenceId = 7001,
                ReversalOfMovementId = 501, State = VacationMovementState.Vigente,
                CreatedAt = new DateTime(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc)
            });
        await db.SaveChangesAsync();
        _queryCounter.Reset();
    }

    public async Task DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Search_matches_only_name_email_and_employee_id()
    {
        var page = await Service().SearchAsync(new EmployeeDirectoryQuery(Search: "Ana María", PageSize: 25));

        var row = Assert.Single(page.Items);
        Assert.Equal(101, row.EmployeeId);
        Assert.DoesNotContain((await Service().SearchAsync(new EmployeeDirectoryQuery(Search: "Finanzas"))).Items, item => item.EmployeeId == 101);
        Assert.DoesNotContain((await Service().SearchAsync(new EmployeeDirectoryQuery(Search: "Administración"))).Items, item => item.EmployeeId == 101);
        Assert.DoesNotContain((await Service().SearchAsync(new EmployeeDirectoryQuery(Search: "Lucía"))).Items, item => item.EmployeeId == 101);
        Assert.DoesNotContain((await Service().SearchAsync(new EmployeeDirectoryQuery(Search: "Analista"))).Items, item => item.EmployeeId == 101);
        Assert.DoesNotContain((await Service().SearchAsync(new EmployeeDirectoryQuery(Search: "70123456"))).Items, item => item.EmployeeId == 101);
        Assert.Equal(101, (await Service().SearchAsync(new EmployeeDirectoryQuery(Search: "101"))).Items.Single().EmployeeId);
        Assert.Equal(101, (await Service().SearchAsync(new EmployeeDirectoryQuery(Search: "#101"))).Items.Single().EmployeeId);
        Assert.Equal(101, (await Service().SearchAsync(new EmployeeDirectoryQuery(Search: "ana.torres@ibr.pe"))).Items.Single().EmployeeId);
    }

    [Fact]
    public async Task Cargo_and_boss_are_independent_server_side_filters()
    {
        var byCargo = await Service().SearchAsync(new EmployeeDirectoryQuery(CargoId: 20));
        Assert.Contains(byCargo.Items, row => row.EmployeeId == 101);
        Assert.DoesNotContain(byCargo.Items, row => row.EmployeeId == 102);

        var byBoss = await Service().SearchAsync(new EmployeeDirectoryQuery(BossEmployeeId: 900));
        Assert.Contains(byBoss.Items, row => row.EmployeeId == 101);
        Assert.Contains(byBoss.Items, row => row.EmployeeId == 102);
        Assert.DoesNotContain(byBoss.Items, row => row.EmployeeId == 900);
    }

    [Fact]
    public async Task Filters_company_status_department_area_and_hire_date_server_side()
    {
        var page = await Service().SearchAsync(new EmployeeDirectoryQuery(
            CompanyId: 2,
            EmploymentStatus: "activo",
            Department: "Finanzas",
            Area: "Administración",
            HireFrom: new DateOnly(2024, 1, 1),
            HireTo: new DateOnly(2024, 12, 31)));

        var row = Assert.Single(page.Items);
        Assert.Equal(101, row.EmployeeId);
        Assert.Equal(1, page.Total);
    }

    [Fact]
    public async Task Directory_query_is_paged_and_uses_a_fixed_number_of_queries()
    {
        var page = await Service().SearchAsync(new EmployeeDirectoryQuery(Page: 2, PageSize: 10));

        Assert.Equal(15, page.TotalEmployees);
        Assert.Equal(15, page.Total);
        Assert.Equal(5, page.Items.Count);
        Assert.Equal(9, _queryCounter.ReaderCommands);
        Assert.Contains(page.Items, row => row.EmployeeId == 900);
        Assert.Equal(4, page.Items.Count(row => row.EmployeeId is >= 111 and <= 114));
    }

    [Fact]
    public async Task Profile_and_movement_reads_keep_source_fields_and_reversal_trace()
    {
        var service = Service();
        var profile = await service.GetProfileAsync(101);
        var movements = await service.GetVacationMovementsAsync(101);

        Assert.NotNull(profile);
        Assert.Equal("Finanzas", profile.Department);
        Assert.Equal("Ventas", profile.BukDepartment);
        Assert.Equal("Lucía Ramos", profile.InternalBoss);
        Assert.Equal(12.5m, profile.StoredBukBalance);
        Assert.Equal("Indeterminado", profile.ContractType);
        Assert.Equal(2, movements.Count);
        Assert.Contains(movements, movement => movement.MovementId == 502 && movement.ReversalOfMovementId == 501);
    }

    [Fact]
    public async Task Opening_profile_reads_one_employee_and_does_not_load_vacation_tables()
    {
        var profile = await Service().GetProfileAsync(101);

        Assert.Equal(101, profile?.EmployeeId);
        Assert.Equal(1, _queryCounter.ReaderCommands);
    }

    [Fact]
    public void Directory_route_requires_both_portal_and_staff_policies()
    {
        var policies = typeof(EmployeesDirectory)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true)
            .Cast<AuthorizeAttribute>()
            .Select(attribute => attribute.Policy)
            .ToArray();

        Assert.Contains(PortalPolicies.GestionMaestros, policies);
        Assert.Contains(PortalPolicies.EffectiveStaff, policies);
    }

    private IEmployeeDirectoryQueryService Service() =>
        new EmployeeDirectoryQueryService(new TestFactory(_options));

    private static Employee Employee(
        int id,
        string name,
        int companyId,
        string status,
        int? areaId,
        int? cargoId,
        int? bossId,
        DateOnly hireDate,
        string? document = null,
        string? email = null,
        string? department = null) => new()
    {
        EmployeeId = id,
        CompanyId = companyId,
        FullName = name,
        Email = email ?? $"{id}@ibr.pe",
        Status = status,
        HireDate = hireDate,
        DocumentNumber = document,
        AreaId = areaId,
        CargoId = cargoId,
        BossIdMap = bossId,
        Departamento = department
    };

    private sealed class TestFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new IbrDbContext(options));
    }

    private sealed class QueryCounter : DbCommandInterceptor
    {
        private int _readerCommands;
        public int ReaderCommands => Volatile.Read(ref _readerCommands);
        public void Reset() => Interlocked.Exchange(ref _readerCommands, 0);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _readerCommands);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
