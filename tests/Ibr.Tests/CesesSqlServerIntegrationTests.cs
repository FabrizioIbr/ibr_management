using Ibr.Application.Ceses;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Ceses;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Ibr.Tests;

/// <summary>
/// Pruebas de integración contra SQL Server real con la misma estrategia de reintentos de la app.
/// Requiere IBR_SQLSERVER_TEST_CONNECTION apuntando a una instancia autorizada para crear una BD temporal.
/// </summary>
[Collection("SqlServerIntegration")]
public sealed class CesesSqlServerIntegrationTests
{
    private const int IbrCompanyId = 2;
    private static readonly DateOnly FechaIngreso = new(2024, 1, 1);
    private static readonly DateOnly FechaCese = new(2026, 10, 31);

    [SqlServerFact]
    public async Task Creacion_en_sqlserver_es_atomica_y_no_duplica()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var sourceConnection = new SqlConnectionStringBuilder(baseConnection);
        var sourceDatabase = sourceConnection.InitialCatalog;
        var databaseName = $"ibr_ceses_it_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await CreateCloneAsync(masterConnection.ConnectionString, sourceDatabase, databaseName);
        try
        {
            var options = BuildOptions(testConnection.ConnectionString, null);
            await SeedAsync(options);
            var service = BuildService(options);

            var created = await service.CreateAsync(Request(91001));

            Assert.True(created.CesadoProcesoID > 0);
            Assert.Equal("112026", created.Periodo);

            await using (var verify = new IbrDbContext(options))
            {
                var expediente = await verify.CesadoProcesos.AsNoTracking()
                    .SingleAsync(item => item.EmployeeID == 91001);
                Assert.Equal(
                    CesesClaves.ExpedienteClave(91001, FechaIngreso, FechaCese, IbrCompanyId),
                    expediente.ExpedienteClave);
                Assert.Equal(1, await verify.CesadoProcesoHistoriales.CountAsync(
                    item => item.CesadoProcesoID == expediente.CesadoProcesoID
                            && item.TipoEvento == TipoEventoCatalogo.Creacion));
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(Request(91001)));

            await using (var verify = new IbrDbContext(options))
            {
                Assert.Equal(1, await verify.CesadoProcesos.CountAsync(item => item.EmployeeID == 91001));
                Assert.Equal(1, await verify.CesadoProcesoHistoriales.CountAsync(
                    item => item.CesadoProcesoID == created.CesadoProcesoID));
            }
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    [SqlServerFact]
    public async Task Fallo_de_auditoria_revierte_el_expediente_completo()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var sourceConnection = new SqlConnectionStringBuilder(baseConnection);
        var sourceDatabase = sourceConnection.InitialCatalog;
        var databaseName = $"ibr_ceses_it_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await CreateCloneAsync(masterConnection.ConnectionString, sourceDatabase, databaseName);
        try
        {
            var options = BuildOptions(testConnection.ConnectionString, null);
            await SeedAsync(options);

            var failingOptions = BuildOptions(testConnection.ConnectionString, new FailOnSecondSaveChangesInterceptor());
            var service = BuildService(failingOptions);

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(Request(91002)));

            await using var verify = new IbrDbContext(options);
            Assert.Equal(0, await verify.CesadoProcesos.CountAsync(item => item.EmployeeID == 91002));
            Assert.Equal(0, await verify.CesadoProcesoHistoriales.CountAsync());
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    [SqlServerFact]
    public async Task Commit_incierto_se_reconoce_sin_duplicar()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var sourceConnection = new SqlConnectionStringBuilder(baseConnection);
        var sourceDatabase = sourceConnection.InitialCatalog;
        var databaseName = $"ibr_ceses_it_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await CreateCloneAsync(masterConnection.ConnectionString, sourceDatabase, databaseName);
        try
        {
            var options = BuildOptions(testConnection.ConnectionString, null);
            await SeedAsync(options);

            var uncertainOptions = BuildOptions(testConnection.ConnectionString, new ThrowAfterCommitInterceptor());
            var service = BuildService(uncertainOptions);

            var created = await service.CreateAsync(Request(91003));

            Assert.True(created.CesadoProcesoID > 0);
            await using var verify = new IbrDbContext(options);
            Assert.Equal(1, await verify.CesadoProcesos.CountAsync(item => item.EmployeeID == 91003));
            Assert.Equal(1, await verify.CesadoProcesoHistoriales.CountAsync(
                item => item.CesadoProcesoID == created.CesadoProcesoID));
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    private static DbContextOptions<IbrDbContext> BuildOptions(
        string connectionString,
        IInterceptor? interceptor)
    {
        var builder = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3));
        if (interceptor is not null) builder.AddInterceptors(interceptor);
        return builder.Options;
    }

    private static CesadoService BuildService(DbContextOptions<IbrDbContext> options)
    {
        var factory = new TestDbContextFactory(options);
        return new CesadoService(
            factory,
            new LiberacionService(factory),
            new FixedClock(new DateTimeOffset(2026, 11, 30, 17, 0, 0, TimeSpan.Zero)),
            null);
    }

    private static CrearCesadoRequest Request(int employeeId) => new()
    {
        EmployeeID = employeeId,
        CompanyID = IbrCompanyId,
        FechaIngreso = FechaIngreso,
        FechaCese = FechaCese,
        Periodo = "112026",
        Liquidacion = null,
        TieneActivoEmpresa = false,
        Actor = "prueba.integracion"
    };

    private static async Task SeedAsync(DbContextOptions<IbrDbContext> options)
    {
        await using var db = new IbrDbContext(options);
        db.Companies.Add(new Company
        {
            CompanyId = IbrCompanyId,
            Name = "IBR Perú",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        db.Employees.AddRange(
            Employee(91001, "71000001"),
            Employee(91002, "71000002"),
            Employee(91003, "71000003"));
        await db.SaveChangesAsync();
    }

    private static Employee Employee(int id, string document) => new()
    {
        EmployeeId = id,
        CompanyId = IbrCompanyId,
        DocumentType = "dni",
        DocumentNumber = document,
        FullName = $"Colaborador Integración {id}",
        Email = $"{document}@example.test",
        HireDate = FechaIngreso,
        FechaCese = FechaCese,
        Status = "inactivo"
    };

    private static async Task CreateCloneAsync(
        string masterConnection,
        string sourceDatabase,
        string cloneDatabase)
    {
        if (string.IsNullOrWhiteSpace(sourceDatabase)
            || string.Equals(sourceDatabase, "master", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "IBR_SQLSERVER_TEST_CONNECTION debe incluir Database=<base origen> para clonar el esquema.");
        }

        await using var connection = new SqlConnection(masterConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 180;
        command.CommandText = $"""
            DBCC CLONEDATABASE([{sourceDatabase}], [{cloneDatabase}])
            WITH NO_STATISTICS, NO_QUERYSTORE;
            ALTER DATABASE [{cloneDatabase}] SET READ_WRITE;
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DropDatabaseAsync(string masterConnection, string databaseName)
    {
        SqlConnection.ClearAllPools();
        await using var connection = new SqlConnection(masterConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 180;
        command.CommandText = $"""
            IF DB_ID(N'{databaseName}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{databaseName}];
            END
            """;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class FailOnSecondSaveChangesInterceptor : SaveChangesInterceptor
    {
        private int _calls;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            _calls++;
            if (_calls == 2) throw new InvalidOperationException("Fallo simulado de auditoría.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class ThrowAfterCommitInterceptor : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(
            System.Data.Common.DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Resultado incierto simulado después del commit.");
    }
}

public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")))
        {
            Skip = "Configura IBR_SQLSERVER_TEST_CONNECTION con Database=<base origen> para ejecutar las pruebas de integración SQL Server.";
        }
    }
}

[CollectionDefinition("SqlServerIntegration", DisableParallelization = true)]
public sealed class SqlServerIntegrationCollection;
