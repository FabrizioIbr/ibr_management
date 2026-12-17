using System.Data;
using System.Text.RegularExpressions;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Preparación focalizada del esquema SQL Server que necesita el fraccionamiento. Evita
/// <c>EnsureCreatedAsync</c> sobre el modelo completo (que arrastra módulos ajenos y una FK
/// histórica Rol/Pórtico con tipos incompatibles). Las tablas de fraccionamiento se crean con la
/// migración 89 real; las tablas de soporte se materializan desde el modelo EF vigente.
/// </summary>
internal static class VacationFractionationSqlServerFixture
{
    private const string Migration89File = "89_2026-12-07_fraccionamiento_7_8_15.sql";

    private static readonly HashSet<string> SupportingTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "Companies",
        "Empleados",
        "Vacaciones_ApiBuk",
        "Vacaciones_Definitions",
        "EmpleadoPeriodos",
        "Vacaciones_LedgerFinal",
        "Vacaciones_Movimientos",
        "Solicitud_Asignaciones",
        "Solicitudes_Vacaciones",
        "Planificacion_Vacaciones",
        "Planificacion_Envios",
        "Planificacion_Envios_Detalle",
        "Planificacion_Conciliacion_Log",
        "Usuarios",
        "Acuerdos_Compra",
        "Indicadores_PoliticaVencidos",
        "Indicadores_Snapshot_Mensual",
        "Indicadores_Ciclo_Captura",
        "Indicadores_Ciclo_Necesidad_Detalle",
        "Indicadores_Objetivos",
        "IntegrationConnections",
        "IntegrationEndpoints",
        "IntegrationRuns",
        "Vacaciones_Consolidacion_Seguimiento",
        "Vacaciones_Consolidacion_Evidencia",
    };

    public static async Task CreateSchemaAsync(IbrDbContext db, bool applyIndicatorsMigration = true)
    {
        var script = db.Database.GenerateCreateScript();
        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync();

        foreach (var batch in SplitBatches(script).Where(IsSupportingBatch))
            await ExecuteBatchAsync(connection, RemoveForeignKeys(batch));

        var migration = await File.ReadAllTextAsync(LocateMigration89());
        await ExecuteBatchAsync(connection, migration);
        if (applyIndicatorsMigration)
        {
            var indicatorsMigration = await File.ReadAllTextAsync(LocateMigration96());
            await ExecuteBatchAsync(connection, indicatorsMigration);
            await ExecuteBatchAsync(connection, indicatorsMigration);
            var exceptionMigration = await File.ReadAllTextAsync(LocateMigration99());
            await ExecuteBatchAsync(connection, exceptionMigration);
        }
    }

    public static async Task DropDatabaseAsync(string masterConnection, string databaseName)
    {
        SqlConnection.ClearAllPools();
        var builder = new SqlConnectionStringBuilder(masterConnection) { Pooling = false };
        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        var escaped = databaseName.Replace("'", "''");
        command.CommandText = $"""
            IF DB_ID(N'{escaped}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{databaseName}];
            END
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static IEnumerable<string> SplitBatches(string script) =>
        Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)
            .Where(batch => !string.IsNullOrWhiteSpace(batch));

    private static bool IsSupportingBatch(string batch)
    {
        var createdTable = Regex.Match(
            batch,
            @"^\s*CREATE\s+TABLE\s+(?:\[dbo\]\.)?\[(?<name>[^\]]+)\]",
            RegexOptions.IgnoreCase);
        if (createdTable.Success)
            return SupportingTables.Contains(createdTable.Groups["name"].Value);

        var createdIndex = Regex.Match(
            batch,
            @"^\s*CREATE\s+(?:UNIQUE\s+)?(?:CLUSTERED\s+|NONCLUSTERED\s+)?INDEX\s+.*?\s+ON\s+(?:\[dbo\]\.)?\[(?<name>[^\]]+)\]",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return createdIndex.Success && SupportingTables.Contains(createdIndex.Groups["name"].Value);
    }

    private static string RemoveForeignKeys(string batch) =>
        Regex.Replace(
            Regex.Replace(
                batch,
                @"^\s*CONSTRAINT\s+\[[^\]]+\]\s+FOREIGN\s+KEY\s+.*?,?\s*$",
                string.Empty,
                RegexOptions.Multiline | RegexOptions.IgnoreCase),
            @",(\s*)\)",
            "$1)",
            RegexOptions.Multiline);

    private static async Task ExecuteBatchAsync(System.Data.Common.DbConnection connection, string batch)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = batch;
        await command.ExecuteNonQueryAsync();
    }

    private static string LocateMigration89()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "db", "migrations", "historical", Migration89File);
                if (File.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException(
            $"No se encontró db/migrations/historical/{Migration89File} para preparar el esquema de fraccionamiento.");
    }

    private static string LocateMigration96()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "db", "migrations", "historical", "96_2026-12-12_indicadores_fotos_objetivos.sql");
                if (File.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException("No se encontró la migración 96 de Indicadores para la prueba aislada.");
    }
    private static string LocateMigration99()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "db", "migrations", "historical", "99_2026-12-12_indicadores_excepciones_versionado.sql");
                if (File.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException("No se encontro la migracion 99 de Indicadores para la prueba aislada.");
    }
}

