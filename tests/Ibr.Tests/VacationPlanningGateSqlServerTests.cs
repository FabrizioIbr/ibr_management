using Ibr.Application.Vacations;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

[Collection("SqlServerIntegration")]
public sealed class VacationPlanningGateSqlServerTests
{
    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero));

    [SqlServerFact]
    public async Task Lock_exclusivo_se_libera_al_dispose_entre_pools_distintos()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_gate_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var test = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var optionsA = Options(test.ConnectionString, "GateA");
            var optionsB = Options(test.ConnectionString, "GateB");

            var gateA = new VacationPlanningGate(new TestDbContextFactory(optionsA), Clock);
            var lease = await gateA.EnterVacationSyncAsync(VacationPlanningGate.VacationEndpointId);
            await lease.DisposeAsync();

            var gateB = new VacationPlanningGate(new TestDbContextFactory(optionsB), Clock);
            var leaseB = await gateB.EnterVacationSyncAsync(VacationPlanningGate.VacationEndpointId);
            await leaseB.DisposeAsync();
        }
        finally
        {
            await ExecuteAsync(master.ConnectionString,
                $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END");
        }
    }

    [SqlServerFact]
    public async Task Sync_Buk_exclusivo_rechaza_escritura_de_planificacion_concurrente()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_gate_plan_sync_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var test = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var gateA = new VacationPlanningGate(new TestDbContextFactory(Options(test.ConnectionString, "GateSync")), Clock);
            var gateB = new VacationPlanningGate(new TestDbContextFactory(Options(test.ConnectionString, "GatePlan")), Clock);
            await using var syncLease = await gateA.EnterVacationSyncAsync(VacationPlanningGate.VacationEndpointId);

            await Assert.ThrowsAsync<VacationPlanningSyncRunningException>(
                () => gateB.EnterPlanningWriteAsync());
        }
        finally
        {
            await ExecuteAsync(master.ConnectionString,
                $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END");
        }
    }

    private static DbContextOptions<IbrDbContext> Options(string connectionString, string applicationName) =>
        new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlServer(new SqlConnectionStringBuilder(connectionString)
            {
                ApplicationName = applicationName,
            }.ConnectionString)
            .Options;

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
