using Ibr.Application.Buk;
using Ibr.Application.Integrations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;

namespace Ibr.Tests;

[Collection("SqlServerIntegration")]
public sealed class VacationDecimalPrecisionSqlServerTests
{
    [SqlServerFact]
    public async Task Migration_90_preserves_values_constraints_supports_scale_four_and_is_idempotent()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_decimal_precision_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var test = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");

        Exception? testFailure = null;
        try
        {
            await CreateLegacySchemaAsync(test.ConnectionString);
            await ExecuteAsync(test.ConnectionString, """
                INSERT dbo.Vacaciones_ApiBuk (EarnedDays) VALUES (29.75);
                INSERT dbo.Vacaciones_LedgerFinal_Historico
                    (Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas,
                     SaldoPendiente, ReservasAprobadas, Suspense)
                VALUES (12.34, 0, 0, 0, 0, 0, 0, 12.34, 0, 0);
                INSERT dbo.Vacaciones_Movimientos (Dias) VALUES (-1.25);
                """);

            var verificationScript = await ReadVerificationQueryAsync();
            var beforeFingerprints = await ReadFingerprintsAsync(
                test.ConnectionString, verificationScript, "ANTES");
            Assert.Equal(56, beforeFingerprints.Count);

            var script = Regex.Replace(await ReadMigration90Async(), @"^\s*GO\s*$", "", RegexOptions.Multiline | RegexOptions.IgnoreCase);

            // El preflight no altera columnas si encuentra una dependencia de índice inesperada.
            await ExecuteAsync(test.ConnectionString,
                "CREATE INDEX IX_Test_ApiBuk_EarnedDays ON dbo.Vacaciones_ApiBuk(EarnedDays);");
            await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(test.ConnectionString, script));
            Assert.Equal(2, await ReadScaleAsync(test.ConnectionString, "Vacaciones_ApiBuk", "EarnedDays"));
            await ExecuteAsync(test.ConnectionString, "DROP INDEX IX_Test_ApiBuk_EarnedDays ON dbo.Vacaciones_ApiBuk;");

            await ExecuteAsync(test.ConnectionString, script);
            Assert.Equal(4, await ReadScaleAsync(test.ConnectionString, "Vacaciones_ApiBuk", "EarnedDays"));
            var afterFingerprints = await ReadFingerprintsAsync(
                test.ConnectionString, verificationScript, "DESPUES");
            Assert.Equal(beforeFingerprints.Keys.Order(), afterFingerprints.Keys.Order());
            foreach (var key in beforeFingerprints.Keys)
                Assert.Equal(beforeFingerprints[key], afterFingerprints[key]);
            Assert.Equal(56, await ReadIntAsync(test.ConnectionString, """
                SELECT COUNT(*) FROM sys.columns c
                JOIN sys.tables t ON t.object_id=c.object_id
                JOIN sys.types ty ON ty.user_type_id=c.user_type_id
                WHERE t.name IN
                    (N'Vacaciones_ApiBuk',N'Vacaciones_Movimientos',N'Vacaciones_Movimientos_Temp',
                     N'Vacaciones_LedgerFinal',N'Vacaciones_LedgerFinal_Historico',N'Vacaciones_LedgerFinal_Temp',
                     N'Vacaciones_Cierres',N'Solicitud_Asignaciones',N'Solicitud_Asignaciones_Temp',
                     N'Planificacion_Vacaciones',N'Planificacion_Envios_Detalle',N'Acuerdos_Compra',
                     N'Convenios_Acumulacion',N'Empleados',N'Vacaciones_Alertas',N'Vacaciones_Alertas_Detalle')
                  AND ty.name=N'decimal' AND c.precision=12 AND c.scale=4
                """));
            Assert.Equal(1, await ReadIntAsync(test.ConnectionString, """
                SELECT COUNT(*) FROM sys.default_constraints
                WHERE parent_object_id=OBJECT_ID(N'dbo.Vacaciones_ApiBuk')
                  AND name=N'DF_Test_Api_Earned' AND definition LIKE N'%0%'
                """));
            Assert.Equal(1, await ReadIntAsync(test.ConnectionString, """
                SELECT is_nullable FROM sys.columns
                WHERE object_id=OBJECT_ID(N'dbo.Empleados') AND name=N'DiasVacacionesAnuales'
                """));

            Assert.Equal(29.75m, await ReadDecimalAsync(test.ConnectionString,
                "SELECT EarnedDays FROM dbo.Vacaciones_ApiBuk"));
            Assert.Equal(12.34m, await ReadDecimalAsync(test.ConnectionString,
                "SELECT Ganadas FROM dbo.Vacaciones_LedgerFinal_Historico"));

            await ExecuteAsync(test.ConnectionString, """
                UPDATE dbo.Vacaciones_ApiBuk SET EarnedDays = 29.5833;
                UPDATE dbo.Vacaciones_Movimientos SET Dias = 0.0001;
                INSERT dbo.Vacaciones_Movimientos (Dias) VALUES (-0.0001);
                INSERT dbo.Solicitud_Asignaciones (Dias) VALUES (0.0001);
                """);
            Assert.Equal(29.5833m, await ReadDecimalAsync(test.ConnectionString,
                "SELECT EarnedDays FROM dbo.Vacaciones_ApiBuk"));
            Assert.Equal(-0.0001m, await ReadDecimalAsync(test.ConnectionString,
                "SELECT TOP (1) Dias FROM dbo.Vacaciones_Movimientos ORDER BY Dias"));
            Assert.Equal(0.0001m, await ReadDecimalAsync(test.ConnectionString,
                "SELECT Dias FROM dbo.Solicitud_Asignaciones"));

            // Una repetición no cambia datos ni el estado/nombre/definición de las CHECK.
            await ExecuteAsync(test.ConnectionString, script);
            Assert.Equal(29.5833m, await ReadDecimalAsync(test.ConnectionString,
                "SELECT EarnedDays FROM dbo.Vacaciones_ApiBuk"));
            Assert.Equal(1, await ReadIntAsync(test.ConnectionString, """
                SELECT COUNT(*) FROM sys.check_constraints
                WHERE parent_object_id=OBJECT_ID(N'dbo.Vacaciones_Movimientos')
                  AND name=N'CK_Test_Mov_Dias' AND is_disabled=0 AND is_not_trusted=0
                  AND definition LIKE N'%Dias%'
                """));
            Assert.Equal(4, await ReadIntAsync(test.ConnectionString, """
                SELECT COUNT(*) FROM sys.check_constraints
                WHERE name IN (N'CK_Test_Mov_Dias',N'CK_Test_MovTemp_Dias',
                               N'CK_Test_Asig_Dias',N'CK_Test_Alertas_Dias')
                  AND is_disabled=0 AND is_not_trusted=0
                """));

            // Completa solo las tablas base que necesitan 91/92 y ejecuta las tres
            // migraciones reales, en orden, sobre esta misma base descartable.
            await AddConsolidationMigrationPrerequisitesAsync(test.ConnectionString);
            var migration91 = await ReadMigrationAsync("91_2026-12-07_consolidacion_seguimiento_evidencia.sql");
            await ExecuteAsync(test.ConnectionString, migration91);
            await ExecuteAsync(test.ConnectionString, migration91);
            Assert.Equal(6, await ReadIntAsync(test.ConnectionString, """
                SELECT COUNT(*) FROM sys.check_constraints
                WHERE parent_object_id IN
                    (OBJECT_ID(N'dbo.Vacaciones_Consolidacion_Seguimiento'),
                     OBJECT_ID(N'dbo.Vacaciones_Consolidacion_Evidencia'))
                  AND is_disabled=0 AND is_not_trusted=0
                """));
            Assert.Equal(4, await ReadScaleAsync(test.ConnectionString,
                "Vacaciones_Consolidacion_Evidencia", "DiasEfectivosObservados"));

            await ExecuteAsync(test.ConnectionString, """
                INSERT dbo.IntegrationConnections
                    (ConnectionName,Provider,BaseUrl,SecretKey,IsEnabled,CreatedAt,AuthType)
                VALUES (N'Buk Principal',N'Buk',N'https://invalid.example.test',N'Test:NeverRead',1,
                        SYSUTCDATETIME(),N'ApiKeyHeader');
                """);
            var migration92 = await ReadMigrationAsync("92_2026-12-07_endpoint_consolidacion_vacacional.sql");
            await ExecuteAsync(test.ConnectionString, migration92);
            await ExecuteAsync(test.ConnectionString, migration92);
            Assert.Equal(1, await ReadIntAsync(test.ConnectionString, """
                SELECT COUNT(*) FROM dbo.IntegrationEndpoints
                WHERE Code=N'vacation-consolidation' AND DisplayName=N'Consolidación y convalidación vacacional'
                  AND CronExpression=N'0 7 * * *' AND TimeZoneId=N'America/Lima'
                  AND IsEnabled=1 AND AutoRunEnabled=0 AND AllowManualRun=1
                """));
            Assert.True(await ReadIntAsync(test.ConnectionString, """
                SELECT EndpointID FROM dbo.IntegrationEndpoints WHERE Code=N'vacation-consolidation'
                """) > 0);

            var endpointId = await ReadIntAsync(test.ConnectionString,
                "SELECT EndpointID FROM dbo.IntegrationEndpoints WHERE Code=N'vacation-consolidation'");
            var contextOptions = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(test.ConnectionString).Options;
            var contextFactory = new SqlTestContextFactory(contextOptions);
            var orchestrator = new CapturingConsolidationOrchestrator();
            var job = new BukVacationConsolidationJob(orchestrator,
                Options.Create(new VacationConsolidationOptions { MaxBatchSize = 10 }));
            var runner = new IntegrationRunner(contextFactory, [job], TimeProvider.System,
                NullLogger<IntegrationRunner>.Instance);
            var runResult = await runner.RunAsync(endpointId, IntegrationTrigger.Manual,
                employeeId: 17245);
            Assert.Equal(IntegrationRunStatus.Success, runResult.Status);
            Assert.Equal(1, runResult.Counts.Fetched);
            Assert.Equal(1, runResult.Counts.Inserted);
            Assert.Equal(1, orchestrator.CallCount);
            Assert.Equal(17245, Assert.Single(orchestrator.LastEmployeeIds!));
            Assert.Equal(runResult.RunId, orchestrator.LastRunId);
            Assert.Equal(0, await ReadIntAsync(test.ConnectionString, """
                SELECT COUNT(*) FROM dbo.IntegrationEndpoints
                WHERE Code=N'vacation-consolidation' AND AutoRunEnabled=1
                """));
        }
        catch (Exception exception)
        {
            testFailure = exception;
        }
        finally
        {
            try
            {
                await DropDatabaseAsync(master.ConnectionString, databaseName);
                Assert.Equal(0, await ReadIntAsync(master.ConnectionString,
                    $"SELECT CASE WHEN DB_ID(N'{databaseName}') IS NULL THEN 0 ELSE 1 END;"));
            }
            catch (Exception cleanupException)
            {
                if (testFailure is null)
                    throw;

                testFailure.Data["DatabaseCleanupException"] = cleanupException;
            }
        }

        if (testFailure is not null)
            ExceptionDispatchInfo.Capture(testFailure).Throw();
    }

    [SqlServerFact]
    public async Task Migration_90_rolls_back_alterations_when_ddl_fails_after_first_column()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_decimal_rollback_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var test = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");

        Exception? testFailure = null;
        try
        {
            await CreateLegacySchemaAsync(test.ConnectionString);
            var script = Regex.Replace(await ReadMigration90Async(), @"^\s*GO\s*$", "", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            await ExecuteAsync(test.ConnectionString, """
                CREATE TRIGGER BlockMigration90AfterFirstAlter
                ON DATABASE
                FOR ALTER_TABLE
                AS
                BEGIN
                    DECLARE @event xml = EVENTDATA();
                    IF @event.value('(/EVENT_INSTANCE/ObjectName)[1]', 'sysname') = N'Acuerdos_Compra'
                        THROW 51999, 'Controlled failure after first Migration 90 ALTER COLUMN.', 1;
                END;
                """);

            var failure = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(test.ConnectionString, script));
            Assert.Contains("Controlled failure", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(56, await ReadIntAsync(test.ConnectionString, """
                SELECT COUNT(*) FROM sys.columns c
                JOIN sys.tables t ON t.object_id=c.object_id
                WHERE t.name IN
                    (N'Vacaciones_ApiBuk',N'Vacaciones_Movimientos',N'Vacaciones_Movimientos_Temp',
                     N'Vacaciones_LedgerFinal',N'Vacaciones_LedgerFinal_Historico',N'Vacaciones_LedgerFinal_Temp',
                     N'Vacaciones_Cierres',N'Solicitud_Asignaciones',N'Solicitud_Asignaciones_Temp',
                     N'Planificacion_Vacaciones',N'Planificacion_Envios_Detalle',N'Acuerdos_Compra',
                     N'Convenios_Acumulacion',N'Empleados',N'Vacaciones_Alertas',N'Vacaciones_Alertas_Detalle')
                  AND c.scale=2
                """));
            Assert.Equal(4, await ReadIntAsync(test.ConnectionString, """
                SELECT COUNT(*) FROM sys.check_constraints
                WHERE name IN (N'CK_Test_Mov_Dias',N'CK_Test_MovTemp_Dias',
                               N'CK_Test_Asig_Dias',N'CK_Test_Alertas_Dias')
                  AND is_disabled=0 AND is_not_trusted=0
                """));
            Assert.Equal(2, await ReadScaleAsync(test.ConnectionString, "Acuerdos_Compra", "DiasComprados"));
            Assert.Equal(2, await ReadScaleAsync(test.ConnectionString, "Vacaciones_ApiBuk", "EarnedDays"));
            await ExecuteAsync(test.ConnectionString, "DROP TRIGGER BlockMigration90AfterFirstAlter ON DATABASE;");
        }
        catch (Exception exception)
        {
            testFailure = exception;
        }
        finally
        {
            try
            {
                await DropDatabaseAsync(master.ConnectionString, databaseName);
            }
            catch (Exception cleanupException)
            {
                if (testFailure is null)
                    throw;

                testFailure.Data["DatabaseCleanupException"] = cleanupException;
            }
        }

        if (testFailure is not null)
            ExceptionDispatchInfo.Capture(testFailure).Throw();
    }

    private static async Task CreateLegacySchemaAsync(string connectionString)
    {
        var columns = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Vacaciones_ApiBuk"] = ["EarnedDays"],
            ["Vacaciones_Movimientos"] = ["Dias"],
            ["Vacaciones_Movimientos_Temp"] = ["Dias"],
            ["Vacaciones_LedgerFinal"] = LedgerColumns(),
            ["Vacaciones_LedgerFinal_Historico"] = LedgerColumns(),
            ["Vacaciones_LedgerFinal_Temp"] = LedgerColumns(),
            ["Vacaciones_Cierres"] = ["DiasDevengados", "DiasGozados", "DerechosReconocidos", "DiasCompensados", "SaldoCierre"],
            ["Solicitud_Asignaciones"] = ["Dias"],
            ["Solicitud_Asignaciones_Temp"] = ["Dias"],
            ["Planificacion_Vacaciones"] = ["DiasPropuestos"],
            ["Planificacion_Envios_Detalle"] = ["Dias"],
            ["Acuerdos_Compra"] = ["DiasComprados"],
            ["Convenios_Acumulacion"] = ["DiasAcumulados"],
            ["Empleados"] = ["DiasVacacionesAnuales", "SaldoActualBuk", "SaldoLegalesBuk", "SaldoLegalesVencidasBuk"],
            ["Vacaciones_Alertas"] = ["DiasRiesgoTotal", "DiasPlanificados", "DiasEjecutados", "DiasDevengoTotal"],
            ["Vacaciones_Alertas_Detalle"] = ["DiasRiesgo", "DiasDevengo", "DiasPlanificados", "DiasEjecutados"],
        };

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        foreach (var (table, names) in columns)
        {
            var definitions = names.Select(name =>
            {
                var nullable = table == "Empleados" && name == "DiasVacacionesAnuales" ? "NULL" : "NOT NULL";
                var defaultConstraint = table == "Vacaciones_ApiBuk" && name == "EarnedDays"
                    ? " CONSTRAINT DF_Test_Api_Earned DEFAULT (0)"
                    : string.Empty;
                return $"[{name}] decimal(10,2){defaultConstraint} {nullable}";
            });
            await ExecuteAsync(connection, $"CREATE TABLE dbo.[{table}] ({string.Join(",", definitions)});");
        }

        await ExecuteAsync(connection, """
            ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
                ADD CONSTRAINT CK_Test_Mov_Dias CHECK (Dias <> 0);
            ALTER TABLE dbo.Vacaciones_Movimientos_Temp WITH CHECK
                ADD CONSTRAINT CK_Test_MovTemp_Dias CHECK (Dias <> 0);
            ALTER TABLE dbo.Solicitud_Asignaciones WITH CHECK
                ADD CONSTRAINT CK_Test_Asig_Dias CHECK (Dias > 0);
            ALTER TABLE dbo.Vacaciones_Alertas WITH CHECK
                ADD CONSTRAINT CK_Test_Alertas_Dias CHECK
                    (DiasRiesgoTotal >= 0 AND DiasPlanificados >= 0 AND DiasEjecutados >= 0 AND DiasDevengoTotal >= 0);
            """);
    }

    private static string[] LedgerColumns() =>
    [
        "Ganadas", "Tomadas", "Compensadas", "Adelantadas", "Vencidas", "Truncas", "Acumuladas",
        "SaldoPendiente", "ReservasAprobadas", "Suspense",
    ];

    private static async Task<string> ReadMigration90Async()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "db", "migrations", "historical", "90_2026-12-07_precision_decimal_vacacional.sql");
                if (File.Exists(candidate)) return await File.ReadAllTextAsync(candidate);
                directory = directory.Parent;
            }
        }
        throw new FileNotFoundException("No se encontró la migración 90.");
    }

    private static async Task<string> ReadMigrationAsync(string fileName)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "db", "migrations", "historical", fileName);
                if (File.Exists(candidate)) return await File.ReadAllTextAsync(candidate);
                directory = directory.Parent;
            }
        }
        throw new FileNotFoundException($"No se encontró la migración {fileName}.");
    }

    private static Task AddConsolidationMigrationPrerequisitesAsync(string connectionString) =>
        ExecuteAsync(connectionString, """
            ALTER TABLE dbo.Empleados ADD EmployeeID int NOT NULL;
            ALTER TABLE dbo.Empleados ADD CONSTRAINT PK_Test_Empleados PRIMARY KEY(EmployeeID);
            ALTER TABLE dbo.Vacaciones_Cierres ADD CierreID int IDENTITY(1,1) NOT NULL;
            ALTER TABLE dbo.Vacaciones_Cierres ADD EmployeeID int NOT NULL;
            ALTER TABLE dbo.Vacaciones_Cierres ADD CONSTRAINT PK_Test_Cierres PRIMARY KEY(CierreID);
            ALTER TABLE dbo.Vacaciones_Cierres ADD CONSTRAINT FK_Test_Cierres_Empleado
                FOREIGN KEY(EmployeeID) REFERENCES dbo.Empleados(EmployeeID);
            CREATE TABLE dbo.IntegrationRuns
            (
                RunID int IDENTITY(1,1) NOT NULL PRIMARY KEY,
                EndpointID int NOT NULL,
                TriggeredByUserID int NULL,
                TriggerType nvarchar(10) NOT NULL,
                Status nvarchar(15) NOT NULL,
                StartedAt datetime2 NOT NULL CONSTRAINT DF_Test_IntegrationRuns_Started DEFAULT (sysutcdatetime()),
                FinishedAt datetime2 NULL,
                Fetched int NOT NULL CONSTRAINT DF_Test_IntegrationRuns_Fetched DEFAULT (0),
                Inserted int NOT NULL CONSTRAINT DF_Test_IntegrationRuns_Inserted DEFAULT (0),
                Updated int NOT NULL CONSTRAINT DF_Test_IntegrationRuns_Updated DEFAULT (0),
                Unchanged int NOT NULL CONSTRAINT DF_Test_IntegrationRuns_Unchanged DEFAULT (0),
                Missing int NOT NULL CONSTRAINT DF_Test_IntegrationRuns_Missing DEFAULT (0),
                Failed int NOT NULL CONSTRAINT DF_Test_IntegrationRuns_Failed DEFAULT (0),
                ErrorMessage nvarchar(1000) NULL
            );
            CREATE TABLE dbo.IntegrationConnections
            (
                ConnectionID int IDENTITY(1,1) NOT NULL PRIMARY KEY,
                ConnectionName nvarchar(100) NOT NULL UNIQUE,
                Provider nvarchar(50) NOT NULL,
                BaseUrl nvarchar(300) NOT NULL,
                AuthHeaderName nvarchar(50) NULL,
                SecretKey nvarchar(200) NOT NULL,
                IsEnabled bit NOT NULL,
                CreatedAt datetime2 NOT NULL,
                UpdatedAt datetime2 NULL,
                AuthType nvarchar(30) NOT NULL
            );
            CREATE TABLE dbo.IntegrationEndpoints
            (
                EndpointID int IDENTITY(1,1) NOT NULL PRIMARY KEY,
                ConnectionID int NOT NULL,
                Code nvarchar(50) NOT NULL,
                Path nvarchar(200) NOT NULL,
                CronExpression nvarchar(50) NULL,
                TimeZoneId nvarchar(50) NOT NULL,
                IsEnabled bit NOT NULL,
                AutoRunEnabled bit NOT NULL,
                AllowManualRun bit NOT NULL,
                RecoveryPolicy nvarchar(20) NOT NULL,
                LastFiredAt datetime2 NULL,
                PageSize int NOT NULL,
                Category nvarchar(40) NOT NULL,
                DisplayOrder int NOT NULL,
                DisplayName nvarchar(150) NULL,
                Description nvarchar(500) NULL,
                SettingsJson nvarchar(max) NULL,
                CreatedAt datetime2 NOT NULL,
                UpdatedAt datetime2 NULL,
                CONSTRAINT UQ_Test_Endpoint_Connection_Code UNIQUE(ConnectionID,Code),
                CONSTRAINT FK_Test_Endpoint_Connection FOREIGN KEY(ConnectionID)
                    REFERENCES dbo.IntegrationConnections(ConnectionID)
            );
            """);

    private static async Task<string> ReadVerificationQueryAsync()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(
                    directory.FullName, "db", "queries", "ledger-vacacional", "05_precision_decimal_verificacion_pre_post.sql");
                if (File.Exists(candidate)) return await File.ReadAllTextAsync(candidate);
                directory = directory.Parent;
            }
        }
        throw new FileNotFoundException("No se encontró la consulta de verificación pre/post de precisión decimal.");
    }

    private static async Task<Dictionary<string, string>> ReadFingerprintsAsync(
        string connectionString,
        string verificationScript,
        string phase)
    {
        var sql = Regex.Replace(
            verificationScript,
            @"DECLARE @Phase varchar\(10\) = '(?:ANTES|DESPUES)';",
            $"DECLARE @Phase varchar(10) = '{phase}';",
            RegexOptions.IgnoreCase);
        var fingerprints = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 180 };
        await using var reader = await command.ExecuteReaderAsync();
        do
        {
            if (reader.FieldCount > 0)
            {
                var hashOrdinal = -1;
                var tableOrdinal = -1;
                var columnOrdinal = -1;
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    switch (reader.GetName(i))
                    {
                        case "FingerprintCanonicoSha256": hashOrdinal = i; break;
                        case "Tabla": tableOrdinal = i; break;
                        case "Columna": columnOrdinal = i; break;
                    }
                }

                while (await reader.ReadAsync())
                {
                    if (hashOrdinal < 0)
                        continue;

                    var key = $"{reader.GetString(tableOrdinal)}.{reader.GetString(columnOrdinal)}";
                    fingerprints.Add(key, reader.GetString(hashOrdinal));
                }
            }
        }
        while (await reader.NextResultAsync());

        return fingerprints;
    }

    private static async Task<int> ReadScaleAsync(string connectionString, string table, string column) =>
        await ReadIntAsync(connectionString, $"""
            SELECT c.scale FROM sys.columns c
            WHERE c.object_id=OBJECT_ID(N'dbo.[{table}]') AND c.name=N'{column}'
            """);

    private static async Task<decimal> ReadDecimalAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return Convert.ToDecimal(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<int> ReadIntAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, sql);
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql)
    {
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DropDatabaseAsync(string masterConnection, string databaseName)
    {
        SqlConnection.ClearAllPools();
        var builder = new SqlConnectionStringBuilder(masterConnection) { Pooling = false };
        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 120;
        command.CommandText = $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END";
        await command.ExecuteNonQueryAsync();
    }

    private sealed class SqlTestContextFactory(DbContextOptions<IbrDbContext> options)
        : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new IbrDbContext(options));
    }

    private sealed class CapturingConsolidationOrchestrator : IVacationConsolidationOrchestrator
    {
        public int CallCount { get; private set; }
        public int? LastRunId { get; private set; }
        public IReadOnlyCollection<int>? LastEmployeeIds { get; private set; }

        public Task<VacationConsolidationRunResult> RunAsync(int connectionId,
            int? integrationRunId = null, CancellationToken cancellationToken = default,
            IReadOnlyCollection<int>? employeeIds = null)
        {
            CallCount++;
            LastRunId = integrationRunId;
            LastEmployeeIds = employeeIds;
            return Task.FromResult(new VacationConsolidationRunResult(1, 1, 1, 0, 0));
        }
    }
}
