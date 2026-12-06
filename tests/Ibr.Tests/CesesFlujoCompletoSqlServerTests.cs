using Ibr.Application.Ceses;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Ceses;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ibr.Tests;

/// <summary>
/// Cadena completa del registro individual de ceses (CreateFromBukAsync) contra SQL Server con
/// EnableRetryOnFailure: respuesta BUK simulada, refresco individual, creación, auditoría y clave.
/// Cada prueba usa una base temporal clonada; nunca escribe en la base operativa.
/// </summary>
[Collection("SqlServerIntegration")]
public sealed class CesesFlujoCompletoSqlServerTests
{
    private const int IbrCompanyId = 2;
    private const int TargetEmployeeId = 18816;
    private const int TargetAreaId = 300;
    private const int ParentAreaId = 200;
    private const int TargetCargoId = 500;
    private static readonly DateOnly FechaIngreso = new(2019, 1, 1);
    private static readonly DateOnly FechaCese = new(2026, 10, 31);
    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 11, 30, 17, 0, 0, TimeSpan.Zero));
    private static readonly DateTime OldMarker = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [SqlServerFact]
    public async Task Creacion_desde_buk_sqlserver_funciona_sin_sync_masivo_y_sin_duplicar()
    {
        await using var database = await TestDatabase.CreateAsync();
        var options = database.Options();
        var connectionId = await SeedAsync(options);

        var api = BuildBukApi();
        var service = BuildService(options, api);

        var created = await service.CreateFromBukAsync(Request(connectionId));

        Assert.True(created.CesadoProcesoID > 0);
        Assert.Equal("112026", created.Periodo);

        await using (var db = new IbrDbContext(options))
        {
            var expediente = await db.CesadoProcesos.AsNoTracking()
                .SingleAsync(item => item.EmployeeID == TargetEmployeeId);
            Assert.Equal(
                CesesClaves.ExpedienteClave(TargetEmployeeId, FechaIngreso, FechaCese, IbrCompanyId),
                expediente.ExpedienteClave);
            Assert.Equal(1, await db.CesadoProcesoHistoriales.CountAsync(
                item => item.CesadoProcesoID == expediente.CesadoProcesoID
                        && item.TipoEvento == TipoEventoCatalogo.Creacion));

            var employee = await db.Employees.AsNoTracking().SingleAsync(item => item.EmployeeId == TargetEmployeeId);
            Assert.Equal("inactivo", employee.Status);
            Assert.Equal(FechaCese, employee.FechaCese);
            Assert.NotEqual(OldMarker, employee.LastSyncAt);

            // Refresco individual: solo el área y el cargo del colaborador (y el área padre) cambian.
            var targetArea = await db.Areas.AsNoTracking().SingleAsync(item => item.AreaId == TargetAreaId);
            var parentArea = await db.Areas.AsNoTracking().SingleAsync(item => item.AreaId == ParentAreaId);
            Assert.NotEqual(OldMarker, targetArea.UpdatedAt);
            Assert.NotEqual(OldMarker, parentArea.UpdatedAt);

            var untouchedAreas = await db.Areas.AsNoTracking()
                .Where(item => item.AreaId >= 1000)
                .ToListAsync();
            Assert.Equal(40, untouchedAreas.Count);
            Assert.All(untouchedAreas, area => Assert.Equal(OldMarker, area.UpdatedAt));

            var untouchedCargos = await db.Cargos.AsNoTracking()
                .Where(item => item.CargoId >= 2000)
                .ToListAsync();
            Assert.Equal(40, untouchedCargos.Count);
            Assert.All(untouchedCargos, cargo => Assert.Equal(OldMarker, cargo.UpdatedAt));

            var untouchedEmployee = await db.Employees.AsNoTracking()
                .SingleAsync(item => item.EmployeeId == 99900);
            Assert.Equal(OldMarker, untouchedEmployee.LastSyncAt);
        }

        // Repetir la operación no debe duplicar expediente ni auditoría.
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateFromBukAsync(Request(connectionId)));
        await using (var verify = new IbrDbContext(options))
        {
            Assert.Equal(1, await verify.CesadoProcesos.CountAsync(item => item.EmployeeID == TargetEmployeeId));
            Assert.Equal(1, await verify.CesadoProcesoHistoriales.CountAsync(
                item => item.TipoEvento == TipoEventoCatalogo.Creacion));
        }
    }

    [SqlServerFact]
    public async Task Refresco_individual_sqlserver_no_falla_por_la_estrategia_de_reintentos()
    {
        await using var database = await TestDatabase.CreateAsync();
        var options = database.Options();
        var connectionId = await SeedAsync(options);

        var api = BuildBukApi();
        var sync = BuildSync(options, api);

        var refreshed = await sync.RefreshEmployeeAsync(connectionId, TargetEmployeeId);

        Assert.True(refreshed.Encontrado);
        Assert.True(refreshed.CeseAplicado);
        await using var db = new IbrDbContext(options);
        var employee = await db.Employees.AsNoTracking().SingleAsync(item => item.EmployeeId == TargetEmployeeId);
        Assert.Equal("inactivo", employee.Status);
        Assert.Equal(FechaCese, employee.FechaCese);
        Assert.Equal(0, await db.CesadoProcesos.CountAsync());
    }

    [SqlServerFact]
    public async Task Fallo_de_persistencia_del_expediente_no_deja_expediente_ni_auditoria()
    {
        await using var database = await TestDatabase.CreateAsync();
        var options = database.Options();
        var connectionId = await SeedAsync(options);

        var api = BuildBukApi();
        var failingOptions = database.Options(new FailOnExpedienteInsertInterceptor());
        var service = BuildService(failingOptions, api);

        await Assert.ThrowsAnyAsync<Exception>(() => service.CreateFromBukAsync(Request(connectionId)));

        await using var db = new IbrDbContext(options);
        Assert.Equal(0, await db.CesadoProcesos.CountAsync(item => item.EmployeeID == TargetEmployeeId));
        Assert.Equal(0, await db.CesadoProcesoHistoriales.CountAsync());
    }

    private static CesadoService BuildService(
        DbContextOptions<IbrDbContext> options,
        IBukApiClient api)
    {
        var factory = new TestDbContextFactory(options);
        var sync = BuildSync(options, api);
        return new CesadoService(
            factory,
            new LiberacionService(factory),
            Clock,
            null,
            new BukEmployeeIndividualService(factory, sync));
    }

    private static BukSyncService BuildSync(DbContextOptions<IbrDbContext> options, IBukApiClient api) =>
        new(
            new TestDbContextFactory(options),
            api,
            Options.Create(new BukOptions { CompanyId = IbrCompanyId, EmployeeDetailDelayMilliseconds = 0 }),
            NullLogger<BukSyncService>.Instance,
            Clock);

    private static CrearCesadoDesdeBukRequest Request(int connectionId) => new()
    {
        ConnectionId = connectionId,
        EmployeeID = TargetEmployeeId,
        CompanyID = IbrCompanyId,
        TipoDocumento = "dni",
        Documento = "70000001",
        FechaIngreso = FechaIngreso,
        FechaCese = FechaCese,
        MotivoCese = "Renuncia",
        Periodo = "112026",
        Liquidacion = null,
        TieneActivoEmpresa = false,
        Actor = "prueba.integracion"
    };

    private static FakeBukApiClient BuildBukApi()
    {
        var api = new FakeBukApiClient();
        api.Areas.Add(new BukArea { Id = ParentAreaId, Name = "División", Status = "active" });
        api.Areas.Add(new BukArea
        {
            Id = TargetAreaId,
            Name = "Operaciones",
            Status = "active",
            ParentArea = new BukAreaParent { Id = ParentAreaId },
            FirstLevelId = ParentAreaId,
            FirstLevelName = "División"
        });
        for (var i = 0; i < 40; i++)
        {
            api.Areas.Add(new BukArea { Id = 1000 + i, Name = $"Área ajena {i}", Status = "active" });
        }

        api.Cargos.Add(new BukCargo
        {
            Id = TargetCargoId,
            Code = "ana",
            Name = "Analista",
            RoleFamily = new BukRoleFamily { Id = 1, Name = "Operaciones" },
            AreaIds = [ParentAreaId, TargetAreaId]
        });
        for (var i = 0; i < 40; i++)
        {
            api.Cargos.Add(new BukCargo { Id = 2000 + i, Code = $"ajeno{i}", Name = $"Cargo ajeno {i}" });
        }

        api.Details[TargetEmployeeId] = new BukEmployee
        {
            Id = TargetEmployeeId,
            PersonId = 5000,
            DocumentType = "dni",
            DocumentNumber = "70000001",
            FirstName = "Colaborador",
            Surname = "Prueba",
            FullName = "Colaborador Prueba",
            Email = "colaborador.prueba@example.test",
            ActiveSince = FechaIngreso.ToString("yyyy-MM-dd"),
            Status = "inactive",
            ActiveUntil = FechaCese.ToString("yyyy-MM-dd"),
            TerminationReason = "Renuncia",
            CurrentJob = new BukEmployeeJob
            {
                CompanyId = IbrCompanyId,
                MainAreaId = TargetAreaId,
                AreaId = ParentAreaId,
                Role = new BukEmployeeRole { Id = TargetCargoId }
            }
        };
        return api;
    }

    private static async Task<int> SeedAsync(DbContextOptions<IbrDbContext> options)
    {
        await using var db = new IbrDbContext(options);
        db.Companies.Add(new Company
        {
            CompanyId = IbrCompanyId,
            Name = "IBR Perú",
            IsActive = true,
            CreatedAt = OldMarker,
            UpdatedAt = OldMarker
        });
        var connection = new IntegrationConnection
        {
            ConnectionName = "Buk Prueba",
            Provider = IntegrationProvider.Buk,
            BaseUrl = "https://buk.example.test",
            AuthType = IntegrationAuthType.ApiKeyHeader,
            AuthHeaderName = "auth_token",
            SecretKey = "Integrations:Buk:Test:Token",
            IsEnabled = true,
            CreatedAt = OldMarker
        };
        db.IntegrationConnections.Add(connection);

        db.Areas.Add(new Area
        {
            AreaId = ParentAreaId,
            Name = "División",
            Status = "active",
            CreatedAt = OldMarker,
            UpdatedAt = OldMarker
        });
        db.Areas.Add(new Area
        {
            AreaId = TargetAreaId,
            Name = "Operaciones",
            Status = "active",
            ParentAreaId = ParentAreaId,
            CreatedAt = OldMarker,
            UpdatedAt = OldMarker
        });
        for (var i = 0; i < 40; i++)
        {
            db.Areas.Add(new Area
            {
                AreaId = 1000 + i,
                Name = $"Área ajena {i}",
                Status = "active",
                CreatedAt = OldMarker,
                UpdatedAt = OldMarker
            });
        }

        db.Cargos.Add(new Cargo
        {
            CargoId = TargetCargoId,
            Code = "ana",
            Name = "Analista",
            CreatedAt = OldMarker,
            UpdatedAt = OldMarker
        });
        for (var i = 0; i < 40; i++)
        {
            db.Cargos.Add(new Cargo
            {
                CargoId = 2000 + i,
                Code = $"ajeno{i}",
                Name = $"Cargo ajeno {i}",
                CreatedAt = OldMarker,
                UpdatedAt = OldMarker
            });
        }

        db.Employees.Add(new Employee
        {
            EmployeeId = TargetEmployeeId,
            CompanyId = IbrCompanyId,
            PersonId = 5000,
            DocumentType = "dni",
            DocumentNumber = "70000001",
            FullName = "Colaborador Prueba",
            Email = "colaborador.prueba@example.test",
            HireDate = FechaIngreso,
            FechaCese = FechaCese,
            Status = "inactivo",
            AreaId = TargetAreaId,
            CargoId = TargetCargoId,
            LastSyncAt = OldMarker
        });
        db.Employees.Add(new Employee
        {
            EmployeeId = 99900,
            CompanyId = IbrCompanyId,
            DocumentType = "dni",
            DocumentNumber = "79999999",
            FullName = "Colaborador Ajeno",
            Email = "ajeno@example.test",
            HireDate = new DateOnly(2020, 1, 1),
            Status = "activo",
            LastSyncAt = OldMarker
        });

        await db.SaveChangesAsync();
        return connection.ConnectionId;
    }

    private sealed class FakeBukApiClient : IBukApiClient
    {
        public List<BukArea> Areas { get; } = [];
        public List<BukCargo> Cargos { get; } = [];
        public Dictionary<int, BukEmployee> Details { get; } = [];

        public Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukArea>>(Areas);

        public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukCargo>>(Cargos);

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEmployee>>(Details.Values.ToList());

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(
            int connectionId, string path, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEmployee>>(Details.Values.ToList());

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(
            int connectionId, string documentNumber, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEmployee>>(
                Details.Values.Where(item => item.DocumentNumber == documentNumber).ToList());

        public Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult(Details.TryGetValue(employeeId, out var detail) ? detail : null);

        public Task<BukEmployeeLookup> LookupEmployeeAsync(
            int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult(Details.TryGetValue(employeeId, out var detail)
                ? new BukEmployeeLookup(BukEmployeeLookupStatus.Found, detail)
                : new BukEmployeeLookup(BukEmployeeLookupStatus.NotFound));

        public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(
            int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEarnedVacation>>([]);

        public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(
            int connectionId, BukVacationRequestFilter? filter, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukVacationRequest>>([]);

        public Task<BukVacationRequest?> GetRequestedVacationAsync(
            int connectionId, int vacationId, CancellationToken cancellationToken) =>
            Task.FromResult<BukVacationRequest?>(null);

        public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukCompany>>([]);

        public Task<BukVacationsAvailable?> GetAvailableVacationsAsync(
            int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult<BukVacationsAvailable?>(null);

        public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(
            int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukVacationDefinition>>([]);
    }

    private sealed class FailOnExpedienteInsertInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var addingExpediente = eventData.Context?.ChangeTracker.Entries<CesadoProceso>()
                .Any(entry => entry.State == EntityState.Added) == true;
            if (addingExpediente)
            {
                throw new InvalidOperationException("Fallo simulado al persistir el expediente.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly string _masterConnection;
        private readonly string _databaseName;
        private readonly string _connectionString;

        private TestDatabase(string masterConnection, string databaseName, string connectionString)
        {
            _masterConnection = masterConnection;
            _databaseName = databaseName;
            _connectionString = connectionString;
        }

        public static async Task<TestDatabase> CreateAsync()
        {
            var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
            var sourceConnection = new SqlConnectionStringBuilder(baseConnection);
            var sourceDatabase = sourceConnection.InitialCatalog;
            var databaseName = $"ibr_ceses_flow_{Guid.NewGuid():N}";
            var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
            var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

            if (string.IsNullOrWhiteSpace(sourceDatabase)
                || string.Equals(sourceDatabase, "master", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "IBR_SQLSERVER_TEST_CONNECTION debe incluir Database=<base origen> para clonar el esquema.");
            }

            // Sólo se lee el esquema de la base de referencia: la prueba escribe exclusivamente en
            // la base temporal clonada (nunca en IBR_SQLSERVER_TEST_CONNECTION).
            await using (var connection = new SqlConnection(masterConnection.ConnectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandTimeout = 300;
                command.CommandText = $"""
                    DBCC CLONEDATABASE([{sourceDatabase}], [{databaseName}])
                    WITH NO_STATISTICS, NO_QUERYSTORE;
                    ALTER DATABASE [{databaseName}] SET READ_WRITE;
                    """;
                await command.ExecuteNonQueryAsync();
            }

            return new TestDatabase(
                masterConnection.ConnectionString,
                databaseName,
                testConnection.ConnectionString);
        }

        public DbContextOptions<IbrDbContext> Options(IInterceptor? interceptor = null)
        {
            var builder = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3));
            if (interceptor is not null) builder.AddInterceptors(interceptor);
            return builder.Options;
        }

        public async ValueTask DisposeAsync()
        {
            SqlConnection.ClearAllPools();
            await using var connection = new SqlConnection(_masterConnection);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 120;
            command.CommandText = $"""
                IF DB_ID(N'{_databaseName}') IS NOT NULL
                BEGIN
                    ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                    DROP DATABASE [{_databaseName}];
                END
                """;
            await command.ExecuteNonQueryAsync();
        }
    }
}
