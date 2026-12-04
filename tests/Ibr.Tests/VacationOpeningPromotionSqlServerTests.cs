using System.Data.Common;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Prueba la promoción atómica de una corrida Temp al Ledger oficial V2 usando SQL Server real.
/// Requiere IBR_OPENING_AZURE_TEST_CONNECTION apuntando a una base de pruebas aislada con
/// migraciones 83, 84 y 85 aplicadas.
/// </summary>
[Collection("SqlServerIntegration")]
public sealed class VacationOpeningPromotionSqlServerTests
{
    private const string TestConnectionVariable = "IBR_OPENING_AZURE_TEST_CONNECTION";
    private const string AllowNonTestDatabaseVariable = "IBR_OPENING_AZURE_ALLOW_NON_TEST_DB";

    [AzureOpeningFact]
    public async Task Promocion_es_atomica_idempotente_y_rollback_restaura_solo_lo_reemplazado()
    {
        var connectionString = Environment.GetEnvironmentVariable(TestConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connectionString));
        EnsureIsolatedDatabase(connectionString);

        await using var admin = new SqlConnection(connectionString);
        await admin.OpenAsync();

        var fixtures = await InsertSyntheticFixturesAsync(admin);
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(connectionString)
                .Options;
            var service = new VacationOpeningPromotionService(new TestDbContextFactory(options));

            var beforeLegacy = await SnapshotAsync(admin, fixtures.EmployeeId);

            var promotion = await service.PromoteAsync(
                fixtures.RunId, new DateOnly(2026, 11, 30), "PromotionTest", CancellationToken.None);
            Assert.True(promotion.Succeeded, promotion.Error);
            Assert.Equal(1, promotion.Employees);
            Assert.Equal(1, promotion.LedgerInserted);
            Assert.Equal(1, promotion.AssignmentsInserted);
            Assert.True(promotion.MovementsInserted >= 3);

            var afterPromotion = await SnapshotAsync(admin, fixtures.EmployeeId);
            Assert.Equal(1, afterPromotion.AnnulledLegacyMovements);
            Assert.Equal(1, afterPromotion.ClosedLegacyLedger);
            Assert.True(afterPromotion.TraceMovements > 0);
            Assert.True(afterPromotion.TraceLedger > 0);

            Assert.Equal(1, await ScalarIntAsync(admin,
                "SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos WHERE OpeningRunId=@run AND Estado='Vigente' AND TipoMovimiento='Goce' AND ReferenciaTipo='Solicitud' AND ReferenciaID=@vacation AND Dias=-2;",
                ("@run", fixtures.RunId), ("@vacation", fixtures.VacationId)));
            Assert.Equal(1, await ScalarIntAsync(admin,
                "SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos WHERE OpeningRunId=@run AND Estado='Vigente' AND TipoMovimiento='Compensacion' AND Dias=-3;",
                ("@run", fixtures.RunId)));
            Assert.Equal(1, await ScalarIntAsync(admin,
                "SELECT COUNT(*) FROM dbo.Vacaciones_LedgerFinal WHERE OpeningRunId=@run AND EsVigente=1 AND ReservasAprobadas=1 AND Suspense=3 AND Confianza='Alta';",
                ("@run", fixtures.RunId)));
            Assert.Equal("Promovido", await ScalarStringAsync(admin,
                "SELECT Estado FROM dbo.Remapeo_Lotes WHERE LoteID=@lote;", ("@lote", fixtures.LoteId)));
            await using (var db = new IbrDbContext(options))
            {
                var reader = new OfficialV2PlanningLedgerReader(new FixedClock(
                    new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero)));
                var snapshot = await reader.LoadAsync(db, [fixtures.EmployeeId], new DateOnly(2026, 12, 4));
                Assert.NotEmpty(snapshot.Rows);
                var projected = snapshot.Rows.FirstOrDefault(row =>
                    row.EmployeeId == fixtures.EmployeeId && row.Period == "2025-2026");
                Assert.NotNull(projected);
                Assert.Equal(2m, projected!.TruncatedDays);
                Assert.Equal(8m, projected.PendingBalance);
            }

            var duplicate = await service.PromoteAsync(
                fixtures.RunId, new DateOnly(2026, 11, 30), "PromotionTest", CancellationToken.None);
            Assert.False(duplicate.Succeeded);
            Assert.Contains("ya fue promovida", duplicate.Error);

            var rollback = await service.RollbackAsync(fixtures.RunId, "PromotionTest", CancellationToken.None);
            Assert.True(rollback.Succeeded, rollback.Error);

            var afterRollback = await SnapshotAsync(admin, fixtures.EmployeeId);
            Assert.Equal(beforeLegacy.LegacyMovementsVigentes, afterRollback.LegacyMovementsVigentes);
            Assert.Equal(beforeLegacy.LegacyLedgerVigentes, afterRollback.LegacyLedgerVigentes);
            Assert.True(afterRollback.TraceMovements > 0);
            Assert.True(afterRollback.TraceLedger > 0);
            Assert.Equal(0, afterRollback.OpeningMovementsVigentes);
            Assert.Equal(0, afterRollback.OpeningLedgerVigentes);
            Assert.Equal("Abierto", await ScalarStringAsync(admin,
                "SELECT Estado FROM dbo.Remapeo_Lotes WHERE LoteID=@lote;", ("@lote", fixtures.LoteId)));
        }
        finally
        {
            await CleanupAsync(admin, fixtures);
        }
    }

    [AzureOpeningFact]
    public async Task Promocion_baja_confianza_queda_pendiente_y_bloquea_lectores_sin_frenar_la_apertura()
    {
        var connectionString = Environment.GetEnvironmentVariable(TestConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connectionString));
        EnsureIsolatedDatabase(connectionString);

        await using var admin = new SqlConnection(connectionString);
        await admin.OpenAsync();

        var fixtures = await InsertSyntheticFixturesAsync(admin, "Baja");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(connectionString)
                .Options;
            var service = new VacationOpeningPromotionService(new TestDbContextFactory(options));

            var promotion = await service.PromoteAsync(
                fixtures.RunId, new DateOnly(2026, 11, 30), "PromotionTest", CancellationToken.None);
            Assert.True(promotion.Succeeded, promotion.Error);
            Assert.Equal(1, promotion.Employees);
            Assert.Equal(1, promotion.LedgerInserted);

            Assert.Equal(1, await ScalarIntAsync(admin,
                "SELECT COUNT(*) FROM dbo.Vacaciones_LedgerFinal WHERE OpeningRunId=@run AND EsVigente=1 AND Confianza='Baja';",
                ("@run", fixtures.RunId)));
            Assert.True(await ScalarIntAsync(admin,
                "SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos WHERE OpeningRunId=@run AND Estado='Vigente' AND EstadoRevision='Revision';",
                ("@run", fixtures.RunId)) > 0);

            await using (var db = new IbrDbContext(options))
            {
                var reader = new OfficialV2PlanningLedgerReader(new FixedClock(
                    new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero)));
                var snapshot = await reader.LoadAsync(db, [fixtures.EmployeeId], new DateOnly(2026, 12, 4));
                Assert.Contains(fixtures.EmployeeId, snapshot.BlockedEmployees);
            }

            var rollback = await service.RollbackAsync(fixtures.RunId, "PromotionTest", CancellationToken.None);
            Assert.True(rollback.Succeeded, rollback.Error);

            var afterRollback = await SnapshotAsync(admin, fixtures.EmployeeId);
            Assert.True(afterRollback.TraceMovements > 0);
            Assert.True(afterRollback.TraceLedger > 0);
            Assert.Equal(0, afterRollback.OpeningMovementsVigentes);
            Assert.Equal(0, afterRollback.OpeningLedgerVigentes);
        }
        finally
        {
            await CleanupAsync(admin, fixtures);
        }
    }

    private static async Task<Snapshot> SnapshotAsync(SqlConnection connection, int employeeId)
    {
        var legacyMovements = await ScalarIntAsync(connection,
            "SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos WHERE EmployeeID=@employee AND SourceSystem IS NULL AND Estado='Vigente';",
            ("@employee", employeeId));
        var legacyLedger = await ScalarIntAsync(connection,
            "SELECT COUNT(*) FROM dbo.Vacaciones_LedgerFinal WHERE EmployeeID=@employee AND OpeningRunId IS NULL AND EsVigente=1;",
            ("@employee", employeeId));
        var annulled = await ScalarIntAsync(connection,
            "SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos WHERE EmployeeID=@employee AND Estado='Anulado';",
            ("@employee", employeeId));
        var closed = await ScalarIntAsync(connection,
            "SELECT COUNT(*) FROM dbo.Vacaciones_LedgerFinal WHERE EmployeeID=@employee AND OpeningRunId IS NULL AND EsVigente=0;",
            ("@employee", employeeId));
        var traceMovements = await ScalarIntAsync(connection,
            "SELECT COUNT(*) FROM dbo.Vacaciones_Apertura_Reemplazos WHERE Tipo='Movimiento' AND MovimientoID IN (SELECT MovimientoID FROM dbo.Vacaciones_Movimientos WHERE EmployeeID=@employee);",
            ("@employee", employeeId));
        var traceLedger = await ScalarIntAsync(connection,
            "SELECT COUNT(*) FROM dbo.Vacaciones_Apertura_Reemplazos WHERE Tipo='Ledger' AND LedgerID IN (SELECT LedgerID FROM dbo.Vacaciones_LedgerFinal WHERE EmployeeID=@employee);",
            ("@employee", employeeId));
        var openingMovements = await ScalarIntAsync(connection,
            "SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos WHERE EmployeeID=@employee AND OpeningRunId IS NOT NULL AND Estado='Vigente';",
            ("@employee", employeeId));
        var openingLedger = await ScalarIntAsync(connection,
            "SELECT COUNT(*) FROM dbo.Vacaciones_LedgerFinal WHERE EmployeeID=@employee AND OpeningRunId IS NOT NULL AND EsVigente=1;",
            ("@employee", employeeId));
        return new Snapshot(legacyMovements, legacyLedger, annulled, closed,
            traceMovements, traceLedger, openingMovements, openingLedger);
    }

    private static async Task<Fixtures> InsertSyntheticFixturesAsync(SqlConnection connection, string confidence = "Alta")
    {
        var companyId = await NextIdAsync(connection, "Companies", "CompanyID");
        var employeeId = await NextIdAsync(connection, "Empleados", "EmployeeID");
        var vacationId = await NextIdAsync(connection, "Solicitudes_Vacaciones", "VacationID");
        var runId = await NextFreeRunIdAsync(connection);

        await ExecuteAsync(connection, null,
            "INSERT INTO Companies (CompanyID, Name, RUC) VALUES (@company, @name, @ruc);",
            ("@company", companyId), ("@name", $"Promo {companyId}"), ("@ruc", $"PROMO-{companyId}"));
        await ExecuteAsync(connection, null,
            "INSERT INTO Empleados (EmployeeID, CompanyID, FullName, Email, TipoDocumento, NumeroDocumento, HireDate, Status) " +
            "VALUES (@employee, @company, @name, @email, 'DNI', @document, @hire, 'activo');",
            ("@employee", employeeId), ("@company", companyId), ("@name", $"Promo {employeeId}"),
            ("@email", $"promo-{employeeId}@example.test"), ("@document", $"P{employeeId}"),
            ("@hire", new DateOnly(2020, 1, 1).ToDateTime(TimeOnly.MinValue)));
        await ExecuteAsync(connection, null,
            "INSERT INTO Solicitudes_Vacaciones (VacationID, EmployeeID, StartDate, EndDate, CalendarDays, WorkingDays, Status, EstadoMapeo) " +
            "VALUES (@vacation, @employee, @start, @end, 2, 2, 'approved', 'Pendiente');",
            ("@vacation", vacationId), ("@employee", employeeId),
            ("@start", new DateOnly(2026, 11, 2).ToDateTime(TimeOnly.MinValue)),
            ("@end", new DateOnly(2026, 11, 3).ToDateTime(TimeOnly.MinValue)));

        var alcance = $"OpeningRun:{runId}|SyntheticPromotionTest";
        var loteId = await ScalarIntAsync(connection,
            "INSERT INTO Remapeo_Lotes (EmployeeID, Estado, Politica, Alcance, Huella, IniciadoPor, IniciadoEl) " +
            "OUTPUT INSERTED.LoteID VALUES (@employee, 'Abierto', 'False', @alcance, @huella, 'PromotionTest', SYSUTCDATETIME());",
            ("@employee", employeeId), ("@alcance", alcance), ("@huella", new string('E', 64)));

        // Histórico oficial que la promoción debe reemplazar.
        await ExecuteAsync(connection, null,
            "INSERT INTO Vacaciones_Movimientos (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias, Motivo, Estado, CreadoPor, CreadoEl) " +
            "VALUES (@employee, 'Devengo', 'Legales', '2025-2026', @fecha, 10, 'Histórico', 'Vigente', 'Legacy', SYSUTCDATETIME());",
            ("@employee", employeeId), ("@fecha", new DateOnly(2025, 1, 1).ToDateTime(TimeOnly.MinValue)));
        await ExecuteAsync(connection, null,
            "INSERT INTO Vacaciones_LedgerFinal (EmployeeID, Periodo, Tipo, Ganadas, Tomadas, Compensadas, Truncas, Acumuladas, SaldoPendiente, CalculadoEl, EsVigente) " +
            "VALUES (@employee, '2025-2026', 'Legales', 10, 0, 0, 0, 0, 10, SYSUTCDATETIME(), 1);",
            ("@employee", employeeId));

        // Temp validada de la corrida.
        await ExecuteAsync(connection, null,
            "INSERT INTO Vacaciones_LedgerFinal_Temp (LoteID, EmployeeID, Periodo, Tipo, Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas, SaldoPendiente, EstadoTemp, CalculadoEl, VinculoLaboralId, EarningPeriodId, OpeningRunId, Confianza, ReservasAprobadas, Suspense) " +
            "VALUES (@lote, @employee, '2025-2026', 'Legales', 10, 2, 0, 0, 0, 2, 0, 8, 'Aprobado', SYSUTCDATETIME(), @vinculo, @earning, @run, @confidence, 1, 3);",
            ("@lote", loteId), ("@employee", employeeId), ("@vinculo", "SYNTH-VINCULO"),
            ("@earning", "EP-2026"), ("@run", runId), ("@confidence", confidence));

        var goceTempId = await InsertTempMovementAsync(connection, loteId, employeeId, "Goce",
            "Legales", "2025-2026", 2, "Opening:Goce", runId, confidence, confidence == "Baja" ? "Revision" : "Aprobado");
        await InsertTempMovementAsync(connection, loteId, employeeId, "Ajuste",
            "Legales", "2025-2026", 8, "Opening:Derechos", runId, confidence, confidence == "Baja" ? "Revision" : "Aprobado");
        await InsertTempMovementAsync(connection, loteId, employeeId, "Ajuste",
            "Truncas", "2025-2026", 2, "Opening:Truncas", runId, confidence, confidence == "Baja" ? "Revision" : "Aprobado");
        await InsertTempMovementAsync(connection, loteId, employeeId, "Compensacion",
            "Legales", null, -3, "Opening:Suspense", runId, confidence, confidence == "Baja" ? "Revision" : "Aprobado");

        await ExecuteAsync(connection, null,
            "INSERT INTO Solicitud_Asignaciones_Temp (LoteID, VacationID, TempMovimientoID, Bolsa, Periodo, Dias, EstadoTemp, VinculoLaboralId, EarningPeriodId) " +
            "VALUES (@lote, @vacation, @movement, 'Legales', '2025-2026', 2, 'Aprobado', @vinculo, @earning);",
            ("@lote", loteId), ("@vacation", vacationId), ("@movement", goceTempId),
            ("@vinculo", "SYNTH-VINCULO"), ("@earning", "EP-2026"));

        return new Fixtures(companyId, employeeId, vacationId, runId, loteId);
    }

    private static async Task<int> InsertTempMovementAsync(
        SqlConnection connection, int loteId, int employeeId, string type, string? bag,
        string? period, decimal days, string sourceKey, int runId, string confidence, string review)
    {
        return await ScalarIntAsync(connection,
            "INSERT INTO Vacaciones_Movimientos_Temp (LoteID, EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias, EstadoTemp, CreatedAt, VinculoLaboralId, EarningPeriodId, PostingKey, SourceSystem, SourceRecordKey, OpeningRunId, Confianza, EstadoRevision) " +
            "OUTPUT INSERTED.TempMovimientoID VALUES (@lote, @employee, @type, @bag, @period, @fecha, @days, 'Aprobado', SYSUTCDATETIME(), 'SYNTH-VINCULO', 'EP-2026', @key, 'Opening', @source, @run, @confidence, @review);",
            ("@lote", loteId), ("@employee", employeeId), ("@type", type), ("@bag", bag), ("@period", period),
            ("@fecha", new DateOnly(2026, 11, 30).ToDateTime(TimeOnly.MinValue)), ("@days", days),
            ("@key", $"Opening:{runId}:{sourceKey}:Synthetic"), ("@source", sourceKey), ("@run", runId),
            ("@confidence", confidence), ("@review", review));
    }

    private static async Task CleanupAsync(SqlConnection connection, Fixtures fixtures)
    {
        await ExecuteAsync(connection, null,
            "DELETE FROM dbo.Vacaciones_Apertura_Reemplazos WHERE OpeningRunId=@run;", ("@run", fixtures.RunId));
        await ExecuteAsync(connection, null,
            "DELETE FROM dbo.Solicitud_Asignaciones WHERE VacationID=@vacation OR MovimientoID IN (SELECT MovimientoID FROM dbo.Vacaciones_Movimientos WHERE EmployeeID=@employee);",
            ("@vacation", fixtures.VacationId), ("@employee", fixtures.EmployeeId));
        await ExecuteAsync(connection, null,
            "DELETE FROM dbo.Vacaciones_Movimientos WHERE EmployeeID=@employee;", ("@employee", fixtures.EmployeeId));
        await ExecuteAsync(connection, null,
            "DELETE FROM dbo.Vacaciones_LedgerFinal WHERE EmployeeID=@employee;", ("@employee", fixtures.EmployeeId));
        await ExecuteAsync(connection, null,
            "DELETE FROM dbo.Solicitud_Asignaciones_Temp WHERE LoteID=@lote;", ("@lote", fixtures.LoteId));
        await ExecuteAsync(connection, null,
            "DELETE FROM dbo.Vacaciones_Movimientos_Temp WHERE LoteID=@lote;", ("@lote", fixtures.LoteId));
        await ExecuteAsync(connection, null,
            "DELETE FROM dbo.Vacaciones_LedgerFinal_Temp WHERE LoteID=@lote;", ("@lote", fixtures.LoteId));
        await ExecuteAsync(connection, null,
            "DELETE FROM dbo.Remapeo_Lotes WHERE LoteID=@lote;", ("@lote", fixtures.LoteId));
        await ExecuteAsync(connection, null,
            "DELETE FROM dbo.Solicitudes_Vacaciones WHERE VacationID=@vacation;", ("@vacation", fixtures.VacationId));
        await ExecuteAsync(connection, null,
            "DELETE FROM dbo.Empleados WHERE EmployeeID=@employee;", ("@employee", fixtures.EmployeeId));
        await ExecuteAsync(connection, null,
            "DELETE FROM dbo.Companies WHERE CompanyID=@company;", ("@company", fixtures.CompanyId));
    }

    private static async Task<int> NextIdAsync(SqlConnection connection, string table, string column) =>
        await ScalarIntAsync(connection, $"SELECT ISNULL(MAX({column}), 0) + 1 FROM dbo.{table};");

    private static async Task<int> NextFreeRunIdAsync(SqlConnection connection)
    {
        var seed = 990_000_000 + Random.Shared.Next(1, 1_000_000);
        while (await ScalarIntAsync(connection,
                   "SELECT COUNT(*) FROM dbo.Remapeo_Lotes WHERE Alcance LIKE @prefix;",
                   ("@prefix", $"OpeningRun:{seed}|%")) > 0)
        {
            seed++;
        }

        return seed;
    }

    private static void EnsureIsolatedDatabase(string? connectionString)
    {
        Assert.False(string.IsNullOrWhiteSpace(connectionString));
        var builder = new SqlConnectionStringBuilder(connectionString);
        var name = builder.InitialCatalog;
        var allow = string.Equals(Environment.GetEnvironmentVariable(AllowNonTestDatabaseVariable), "1",
            StringComparison.OrdinalIgnoreCase);
        if (allow) return;
        Assert.True(name.Contains("test", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("prueba", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("staging", StringComparison.OrdinalIgnoreCase),
            "La conexión de prueba debe apuntar a una base de test/prueba/staging.");
    }

    private static async Task ExecuteAsync(
        SqlConnection connection, SqlTransaction? transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> ScalarIntAsync(
        SqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var result = await command.ExecuteScalarAsync();
        return result is null || result == DBNull.Value ? 0 : Convert.ToInt32(result);
    }

    private static async Task<string?> ScalarStringAsync(
        SqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var result = await command.ExecuteScalarAsync();
        return result is null || result == DBNull.Value ? null : Convert.ToString(result);
    }

    private sealed record Fixtures(int CompanyId, int EmployeeId, int VacationId, int RunId, int LoteId);

    private sealed record Snapshot(
        int LegacyMovementsVigentes,
        int LegacyLedgerVigentes,
        int AnnulledLegacyMovements,
        int ClosedLegacyLedger,
        int TraceMovements,
        int TraceLedger,
        int OpeningMovementsVigentes,
        int OpeningLedgerVigentes);
}
