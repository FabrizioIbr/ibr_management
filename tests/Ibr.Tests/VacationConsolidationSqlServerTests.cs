using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ibr.Tests;

[Collection("SqlServerIntegration")]
public sealed class VacationConsolidationSqlServerTests
{
    [SqlServerFact]
    public async Task Migration_91_enforces_tracking_evidence_decimal_and_employee_lock_across_contexts()
    {
        var configured = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var source = new SqlConnectionStringBuilder(configured);
        Assert.Equal("ibr_management_test", source.InitialCatalog, ignoreCase: true);
        var host = source.DataSource.Replace("tcp:", "", StringComparison.OrdinalIgnoreCase).Split(',')[0];
        Assert.Contains(host, new[] { "127.0.0.1", "localhost", ".", "(local)", "PEAR-ETR3000058" }, StringComparer.OrdinalIgnoreCase);

        var probe = new SqlConnection(configured);
        await probe.OpenAsync();
        await using (var command = probe.CreateCommand())
        {
            command.CommandText = "SELECT DB_NAME()";
            Assert.Equal("ibr_management_test", (string?)await command.ExecuteScalarAsync());
        }
        await probe.DisposeAsync();

        var database = $"ibr_consolidation_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(configured) { InitialCatalog = "master" };
        var isolated = new SqlConnectionStringBuilder(configured) { InitialCatalog = database };
        Exception? failure = null;
        try
        {
            await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
            await ExecuteAsync(isolated.ConnectionString, """
                CREATE TABLE dbo.Empleados(EmployeeID int NOT NULL CONSTRAINT PK_TestEmpleados PRIMARY KEY);
                CREATE TABLE dbo.Vacaciones_Cierres(CierreID int IDENTITY(1,1) NOT NULL CONSTRAINT PK_TestCierres PRIMARY KEY, EmployeeID int NOT NULL);
                CREATE TABLE dbo.IntegrationRuns(RunID int IDENTITY(1,1) NOT NULL CONSTRAINT PK_TestRuns PRIMARY KEY);
                CREATE TABLE dbo.Vacaciones_ApiBuk(ApiPeriodoID int IDENTITY(1,1) NOT NULL PRIMARY KEY, EarnedDays decimal(12,4) NOT NULL);
                INSERT dbo.Empleados(EmployeeID) VALUES (17245);
                """);
            var migration = await ReadMigration91Async();
            await ExecuteAsync(isolated.ConnectionString, migration);
            await ExecuteAsync(isolated.ConnectionString, migration); // repetición idempotente

            await ExecuteAsync(isolated.ConnectionString, """
                INSERT dbo.Vacaciones_Consolidacion_Seguimiento
                    (EmployeeID,VinculoLaboralId,EarningPeriodId,FechaAniversario,Estado)
                VALUES (17245,N'L-17245',N'2026-2027','2026-12-07',N'PendingEvidence');
                INSERT dbo.Vacaciones_Consolidacion_Evidencia
                    (EmployeeID,VinculoLaboralId,EarningPeriodId,ConsultadoEl,ResultadoConsulta,
                     RespuestaCompleta,DiasEfectivosObservados,HuellaSha256,Evaluacion,SeguimientoID)
                SELECT 17245,N'L-17245',N'2026-2027',sysutcdatetime(),N'CompleteValid',1,
                       29.5833,REPLICATE('A',64),N'Accepted',SeguimientoID
                FROM dbo.Vacaciones_Consolidacion_Seguimiento;
                """);
            Assert.Equal(29.5833m, await ReadDecimalAsync(isolated.ConnectionString,
                "SELECT DiasEfectivosObservados FROM dbo.Vacaciones_Consolidacion_Evidencia"));

            await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(isolated.ConnectionString, """
                INSERT dbo.Vacaciones_Consolidacion_Seguimiento
                    (EmployeeID,VinculoLaboralId,EarningPeriodId,FechaAniversario,Estado)
                VALUES (17245,N'L-17245',N'2026-2027','2026-12-07',N'PendingEvidence');
                """));
            await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(isolated.ConnectionString, """
                INSERT dbo.Vacaciones_Consolidacion_Seguimiento
                    (EmployeeID,VinculoLaboralId,EarningPeriodId,FechaAniversario,Estado)
                VALUES (17245,N'L-OTHER',N'2027-2028','2027-12-07',N'NotAState');
                """));

            var services = new ServiceCollection();
            services.AddDbContextFactory<IbrDbContext>(options => options.UseSqlServer(isolated.ConnectionString));
            await using var provider = services.BuildServiceProvider();
            var coordinator = new VacationBukFeedCoordinator(provider.GetRequiredService<IDbContextFactory<IbrDbContext>>());
            var first = await coordinator.EnterAsync(17245);
            var secondTask = coordinator.EnterAsync(17245);
            await Task.Delay(250);
            Assert.False(secondTask.IsCompleted);
            await first.DisposeAsync();
            var second = await secondTask.WaitAsync(TimeSpan.FromSeconds(10));
            await second.DisposeAsync();

            var held = await coordinator.EnterAsync(17245);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await coordinator.EnterAsync(17245, cancellation.Token));
            await held.DisposeAsync();
            await using (var afterCancellation = await coordinator.EnterAsync(17245).WaitAsync(TimeSpan.FromSeconds(10)))
            {
            }

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await using var lease = await coordinator.EnterAsync(17245);
                throw new InvalidOperationException("Controlled failure while holding the employee lock.");
            });
            await using (var afterFailure = await coordinator.EnterAsync(17245).WaitAsync(TimeSpan.FromSeconds(10)))
            {
            }
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            try
            {
                await ExecuteAsync(master.ConnectionString, $"""
                    IF DB_ID(N'{database}') IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{database}];
                    END
                    """, timeoutSeconds: 15);
                await ExecuteAsync(master.ConnectionString,
                    $"IF DB_ID(N'{database}') IS NOT NULL THROW 51999, 'Temporary validation database remains after cleanup.', 1;",
                    timeoutSeconds: 15);
            }
            catch when (failure is not null)
            {
                // Conserva la excepción de validación; la limpieza es secundaria.
            }
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql, int timeoutSeconds = 90)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = timeoutSeconds;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<decimal> ReadDecimalAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToDecimal(await command.ExecuteScalarAsync());
    }

    private static async Task<string> ReadMigration91Async()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "db", "migrations", "historical",
                    "91_2026-12-07_consolidacion_seguimiento_evidencia.sql");
                if (File.Exists(candidate)) return await File.ReadAllTextAsync(candidate);
                directory = directory.Parent;
            }
        }
        throw new FileNotFoundException("No se encontró la migración 91.");
    }
}
