using System.Data.Common;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;

namespace Ibr.Tests;

/// <summary>
/// Habilita la prueba solo cuando existe una conexión explícita a una base de pruebas aislada.
/// No requiere editar Skip ni atributos: basta con definir la variable de entorno.
/// </summary>
public sealed class AzureOpeningFactAttribute : FactAttribute
{
    public AzureOpeningFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("IBR_OPENING_AZURE_TEST_CONNECTION")))
        {
            Skip = "Requiere IBR_OPENING_AZURE_TEST_CONNECTION apuntando a una base de pruebas aislada.";
        }
    }
}

[Collection("SqlServerIntegration")]
public sealed class VacationOpeningStagingWriterAzureTests
{
    private const string TestConnectionVariable = "IBR_OPENING_AZURE_TEST_CONNECTION";
    private const string AllowNonTestDatabaseVariable = "IBR_OPENING_AZURE_ALLOW_NON_TEST_DB";

    [AzureOpeningFact]
    public async Task Escritor_Temp_Azure_valida_fixtures_concurrencia_idempotencia_conflicto_y_rollback()
    {
        var connectionString = Environment.GetEnvironmentVariable(TestConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connectionString));
        EnsureIsolatedDatabase(connectionString);

        await using var admin = new SqlConnection(connectionString);
        await admin.OpenAsync();

        var fixtures = await InsertSyntheticFixturesAsync(admin);
        try
        {
            var officialBefore = await OfficialSnapshotAsync(admin);

            await VerifyConcurrencyAndIdempotencyAsync(connectionString, fixtures);
            await VerifyIdentityConflictsAsync(connectionString, fixtures);
            await VerifyFullRollbackAsync(connectionString, fixtures);

            var officialAfter = await OfficialSnapshotAsync(admin);
            Assert.Equal(officialBefore, officialAfter);
        }
        finally
        {
            await CleanupAsync(admin, fixtures);
        }
    }

    private static async Task VerifyConcurrencyAndIdempotencyAsync(
        string connectionString,
        Fixtures fixtures)
    {
        var request = BuildRequest(fixtures.RunId, fixtures.EmployeeId, fixtures.VacationId);

        await using var connectionA = new SqlConnection(connectionString);
        await using var connectionB = new SqlConnection(connectionString);
        await connectionA.OpenAsync();
        await connectionB.OpenAsync();

        await using var transactionA = (SqlTransaction)await connectionA.BeginTransactionAsync();
        await using var transactionB = (SqlTransaction)await connectionB.BeginTransactionAsync();

        var first = await VacationOpeningStagingWriter.StageCoreAsync(
            request, connectionA, transactionA, CancellationToken.None);
        Assert.True(first.Committed);

        var secondTask = VacationOpeningStagingWriter.StageCoreAsync(
            request, connectionB, transactionB, CancellationToken.None);

        await Task.Delay(500);
        Assert.False(secondTask.IsCompleted,
            "La segunda conexión debió quedar bloqueada por la identidad de corrida.");

        await transactionA.CommitAsync();
        var second = await secondTask;
        Assert.True(second.Committed);
        await transactionB.CommitAsync();

        var loteId = await ScalarIntAsync(connectionA, null,
            "SELECT TOP 1 LoteID FROM Remapeo_Lotes WHERE Alcance LIKE @alcance;",
            ("@alcance", ScopePattern(fixtures.RunId)));
        Assert.True(loteId > 0);

        var movementCount = await ScalarIntAsync(connectionA, null,
            "SELECT COUNT_BIG(*) FROM Vacaciones_Movimientos_Temp WHERE LoteID = @lote;",
            ("@lote", loteId));
        var ledgerCount = await ScalarIntAsync(connectionA, null,
            "SELECT COUNT_BIG(*) FROM Vacaciones_LedgerFinal_Temp WHERE LoteID = @lote;",
            ("@lote", loteId));
        var assignmentCount = await ScalarIntAsync(connectionA, null,
            "SELECT COUNT_BIG(*) FROM Solicitud_Asignaciones_Temp WHERE LoteID = @lote;",
            ("@lote", loteId));
        var conventionCount = await ScalarIntAsync(connectionA, null,
            "SELECT COUNT_BIG(*) FROM Convenios_Acumulacion_Temp WHERE LoteID = @lote;",
            ("@lote", loteId));

        Assert.True(movementCount >= 4);
        Assert.Equal(1, ledgerCount);
        Assert.Equal(1, assignmentCount);
        Assert.Equal(1, conventionCount);

        await VerifyForeignKeysAsync(connectionA, loteId);
        await VerifyCheckConstraintAsync(connectionString, loteId, fixtures.EmployeeId);

        // El reintento idempotente sobre otra conexión no duplica ninguna tabla.
        await using var connectionC = new SqlConnection(connectionString);
        await connectionC.OpenAsync();
        await using var transactionC = (SqlTransaction)await connectionC.BeginTransactionAsync();
        await VacationOpeningStagingWriter.StageCoreAsync(request, connectionC, transactionC, CancellationToken.None);
        await transactionC.CommitAsync();

        Assert.Equal(movementCount, await ScalarIntAsync(connectionC, null,
            "SELECT COUNT_BIG(*) FROM Vacaciones_Movimientos_Temp WHERE LoteID = @lote;", ("@lote", loteId)));
        Assert.Equal(ledgerCount, await ScalarIntAsync(connectionC, null,
            "SELECT COUNT_BIG(*) FROM Vacaciones_LedgerFinal_Temp WHERE LoteID = @lote;", ("@lote", loteId)));
        Assert.Equal(assignmentCount, await ScalarIntAsync(connectionC, null,
            "SELECT COUNT_BIG(*) FROM Solicitud_Asignaciones_Temp WHERE LoteID = @lote;", ("@lote", loteId)));
        Assert.Equal(conventionCount, await ScalarIntAsync(connectionC, null,
            "SELECT COUNT_BIG(*) FROM Convenios_Acumulacion_Temp WHERE LoteID = @lote;", ("@lote", loteId)));
    }

    private static async Task VerifyForeignKeysAsync(SqlConnection connection, int loteId)
    {
        Assert.Equal(0, await ScalarIntAsync(connection, null,
            "SELECT COUNT_BIG(*) FROM Vacaciones_Movimientos_Temp m " +
            "LEFT JOIN Remapeo_Lotes l ON l.LoteID = m.LoteID " +
            "LEFT JOIN Empleados e ON e.EmployeeID = m.EmployeeID " +
            "WHERE m.LoteID = @lote AND (l.LoteID IS NULL OR e.EmployeeID IS NULL);",
            ("@lote", loteId)));

        Assert.Equal(0, await ScalarIntAsync(connection, null,
            "SELECT COUNT_BIG(*) FROM Solicitud_Asignaciones_Temp a " +
            "LEFT JOIN Remapeo_Lotes l ON l.LoteID = a.LoteID " +
            "LEFT JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID " +
            "LEFT JOIN Vacaciones_Movimientos_Temp m ON m.TempMovimientoID = a.TempMovimientoID " +
            "WHERE a.LoteID = @lote AND (l.LoteID IS NULL OR s.VacationID IS NULL OR m.TempMovimientoID IS NULL);",
            ("@lote", loteId)));

        Assert.Equal(0, await ScalarIntAsync(connection, null,
            "SELECT COUNT_BIG(*) FROM Convenios_Acumulacion_Temp c " +
            "LEFT JOIN Remapeo_Lotes l ON l.LoteID = c.LoteID " +
            "LEFT JOIN Empleados e ON e.EmployeeID = c.EmployeeID " +
            "WHERE c.LoteID = @lote AND (l.LoteID IS NULL OR e.EmployeeID IS NULL);",
            ("@lote", loteId)));
    }

    private static async Task VerifyCheckConstraintAsync(string connectionString, int loteId, int employeeId)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        transaction.Save("check_temp");
        try
        {
            await ExecuteAsync(connection, transaction,
                "INSERT INTO Vacaciones_Movimientos_Temp " +
                "(LoteID, EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias, EstadoTemp) " +
                "VALUES (@lote, @employee, 'Ajuste', NULL, NULL, @fecha, 0, 'Borrador');",
                ("@lote", loteId), ("@employee", employeeId),
                ("@fecha", new DateOnly(2026, 11, 30).ToDateTime(TimeOnly.MinValue)));
            Assert.Fail("CK_Mov_Temp_Dias no rechazó Dias = 0.");
        }
        catch (SqlException)
        {
            transaction.Rollback("check_temp");
        }

        await transaction.RollbackAsync();
    }

    private static async Task VerifyIdentityConflictsAsync(string connectionString, Fixtures fixtures)
    {
        var request = BuildRequest(fixtures.RunId, fixtures.EmployeeId, fixtures.VacationId);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        await using (var transaction = (SqlTransaction)await connection.BeginTransactionAsync())
        {
            var otherCutoff = request with { CutoffDate = request.CutoffDate.AddDays(1) };
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                VacationOpeningStagingWriter.StageCoreAsync(
                    otherCutoff, connection, transaction, CancellationToken.None));
            await transaction.RollbackAsync();
        }

        await using (var transaction = (SqlTransaction)await connection.BeginTransactionAsync())
        {
            var changedItem = request.Items[0] with { DerechosGenerados = 11m, Neto = 10m };
            var otherContent = request with { Items = [changedItem] };
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                VacationOpeningStagingWriter.StageCoreAsync(
                    otherContent, connection, transaction, CancellationToken.None));
            await transaction.RollbackAsync();
        }
    }

    private static async Task VerifyFullRollbackAsync(string connectionString, Fixtures fixtures)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        var request = BuildRequest(fixtures.RollbackRunId, fixtures.RollbackEmployeeId, fixtures.RollbackVacationId);
        await VacationOpeningStagingWriter.StageCoreAsync(request, connection, transaction, CancellationToken.None);

        var loteId = await ScalarIntAsync(connection, transaction,
            "SELECT TOP 1 LoteID FROM Remapeo_Lotes WHERE Alcance LIKE @alcance;",
            ("@alcance", ScopePattern(fixtures.RollbackRunId)));
        Assert.True(loteId > 0);

        await AssertTablesHaveRowsAsync(connection, transaction, loteId, expectedRows: true);

        await transaction.RollbackAsync();

        await AssertTablesHaveRowsAsync(connection, null, loteId, expectedRows: false);
    }

    private static async Task AssertTablesHaveRowsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        int loteId,
        bool expectedRows)
    {
        var tables = new[]
        {
            ("Remapeo_Lotes", "LoteID = @lote"),
            ("Vacaciones_Movimientos_Temp", "LoteID = @lote"),
            ("Vacaciones_LedgerFinal_Temp", "LoteID = @lote"),
            ("Solicitud_Asignaciones_Temp", "LoteID = @lote"),
            ("Convenios_Acumulacion_Temp", "LoteID = @lote"),
        };

        foreach (var (table, filter) in tables)
        {
            var count = await ScalarIntAsync(connection, transaction,
                $"SELECT COUNT_BIG(*) FROM {table} WHERE {filter};", ("@lote", loteId));
            if (expectedRows) Assert.True(count > 0, $"{table} no contiene filas antes del rollback.");
            else Assert.Equal(0, count);
        }
    }

    private static async Task<Fixtures> InsertSyntheticFixturesAsync(SqlConnection connection)
    {
        var companyId = await NextIdAsync(connection, "Companies", "CompanyID");
        var employeeId = await NextIdAsync(connection, "Empleados", "EmployeeID");
        var vacationId = await NextIdAsync(connection, "Solicitudes_Vacaciones", "VacationID");
        var rollbackEmployeeId = employeeId + 1;
        var rollbackVacationId = vacationId + 1;
        var runId = await NextFreeRunIdAsync(connection);
        var rollbackRunId = await NextFreeRunIdAsync(connection, runId);

        await ExecuteAsync(connection, null,
            "INSERT INTO Companies (CompanyID, Name, RUC) VALUES (@company, @name, @ruc);",
            ("@company", companyId),
            ("@name", $"Empresa sintética {companyId}"),
            ("@ruc", $"TEST-{companyId}"));

        await ExecuteAsync(connection, null,
            "INSERT INTO Empleados (EmployeeID, CompanyID, FullName, Email, TipoDocumento, NumeroDocumento, HireDate, Status) " +
            "VALUES (@employee, @company, @name, @email, 'DNI', @document, @hire, 'activo');",
            ("@employee", employeeId),
            ("@company", companyId),
            ("@name", $"Colaborador sintético {employeeId}"),
            ("@email", $"test-{employeeId}@example.test"),
            ("@document", $"T{employeeId}"),
            ("@hire", new DateOnly(2020, 1, 1).ToDateTime(TimeOnly.MinValue)));

        await ExecuteAsync(connection, null,
            "INSERT INTO Solicitudes_Vacaciones " +
            "(VacationID, EmployeeID, StartDate, EndDate, CalendarDays, WorkingDays, Status, EstadoMapeo) " +
            "VALUES (@vacation, @employee, @start, @end, 1, 1, 'approved', 'Pendiente');",
            ("@vacation", vacationId),
            ("@employee", employeeId),
            ("@start", new DateOnly(2026, 11, 2).ToDateTime(TimeOnly.MinValue)),
            ("@end", new DateOnly(2026, 11, 2).ToDateTime(TimeOnly.MinValue)));

        await ExecuteAsync(connection, null,
            "INSERT INTO Empleados (EmployeeID, CompanyID, FullName, Email, TipoDocumento, NumeroDocumento, HireDate, Status) " +
            "VALUES (@employee, @company, @name, @email, 'DNI', @document, @hire, 'activo');",
            ("@employee", rollbackEmployeeId),
            ("@company", companyId),
            ("@name", $"Colaborador rollback sintético {rollbackEmployeeId}"),
            ("@email", $"test-{rollbackEmployeeId}@example.test"),
            ("@document", $"T{rollbackEmployeeId}"),
            ("@hire", new DateOnly(2020, 1, 1).ToDateTime(TimeOnly.MinValue)));

        await ExecuteAsync(connection, null,
            "INSERT INTO Solicitudes_Vacaciones " +
            "(VacationID, EmployeeID, StartDate, EndDate, CalendarDays, WorkingDays, Status, EstadoMapeo) " +
            "VALUES (@vacation, @employee, @start, @end, 1, 1, 'approved', 'Pendiente');",
            ("@vacation", rollbackVacationId),
            ("@employee", rollbackEmployeeId),
            ("@start", new DateOnly(2026, 11, 2).ToDateTime(TimeOnly.MinValue)),
            ("@end", new DateOnly(2026, 11, 2).ToDateTime(TimeOnly.MinValue)));

        return new Fixtures(
            companyId, employeeId, vacationId, rollbackEmployeeId, rollbackVacationId, runId, rollbackRunId);
    }


    [AzureOpeningFact]
    public async Task Escritor_Temp_transiciona_846_a_847_y_persiste_ac_vn_y_suspense_una_vez()
    {
        var connectionString = Environment.GetEnvironmentVariable(TestConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connectionString));
        EnsureIsolatedDatabase(connectionString);

        await using var admin = new SqlConnection(connectionString);
        await admin.OpenAsync();
        var fixtures = await InsertSyntheticFixturesAsync(admin);
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

            var request846 = BuildRequest(fixtures.RunId, fixtures.EmployeeId, fixtures.VacationId);
            await VacationOpeningStagingWriter.StageCoreAsync(
                request846, connection, transaction, CancellationToken.None);

            var lote846 = await ScalarIntAsync(connection, transaction,
                "SELECT TOP 1 LoteID FROM Remapeo_Lotes WHERE Alcance LIKE @alcance AND EmployeeID = @employee;",
                ("@alcance", ScopePattern(fixtures.RunId)), ("@employee", fixtures.EmployeeId));
            var movements846 = await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_Movimientos_Temp WHERE LoteID = @lote;", ("@lote", lote846));

            var corrected = new VacationOpeningCandidateResult(
                EmployeeId: fixtures.EmployeeId,
                VinculoLaboralId: "SYNTHETIC-VINCULO",
                Period: "2025-2026",
                Bag: VacationMovementBag.Legales,
                Confidence: VacationOpeningConfidence.Alta,
                Status: "Aceptado",
                Reason: null,
                DerechosGenerados: 10m,
                TruncasGeneradas: 0m,
                GoceEfectivo: 0m,
                Compensaciones: 0m,
                ReservasAprobadas: 0m,
                Neto: 10m,
                Suspense: 0m,
                BukBalance: null,
                BukDifference: null,
                PostingKey: $"Opening:{fixtures.RollbackRunId}:{fixtures.EmployeeId}:2025-2026:Legales:corrected",
                SourceHash: new string('C', 64),
                RequiresReview: false,
                IsSuspense: false,
                GoceMacro: 0m,
                GoceSolicitudes: 0m,
                Acumuladas: 1m,
                LedgerType: VacationLedgerCategory.LegalesVencidas);
            var suspense = new VacationOpeningCandidateResult(
                EmployeeId: fixtures.EmployeeId,
                VinculoLaboralId: "SYNTHETIC-VINCULO",
                Period: string.Empty,
                Bag: VacationMovementBag.Legales,
                Confidence: VacationOpeningConfidence.Alta,
                Status: "Aceptado",
                Reason: null,
                DerechosGenerados: 0m,
                TruncasGeneradas: 0m,
                GoceEfectivo: 0m,
                Compensaciones: 0m,
                ReservasAprobadas: 0m,
                Neto: 0m,
                Suspense: 5m,
                BukBalance: null,
                BukDifference: null,
                PostingKey: $"Opening:{fixtures.RollbackRunId}:{fixtures.EmployeeId}:suspense:corrected",
                SourceHash: new string('D', 64),
                RequiresReview: false,
                IsSuspense: true,
                GoceMacro: 0m,
                GoceSolicitudes: 0m);
            var request847 = new VacationOpeningStagingRequest(
                fixtures.RollbackRunId,
                request846.CutoffDate,
                [corrected, suspense],
                Actor: "TransitionTest",
                SourceIntegrityOk: true,
                SupersedeOpeningRunId: fixtures.RunId);

            await VacationOpeningStagingWriter.StageCoreAsync(
                request847, connection, transaction, CancellationToken.None);

            Assert.Equal("Descartado", await ScalarStringAsync(connection, transaction,
                "SELECT Estado FROM Remapeo_Lotes WHERE LoteID = @lote;", ("@lote", lote846)));
            Assert.Equal(movements846, await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_Movimientos_Temp WHERE LoteID = @lote;", ("@lote", lote846)));

            var lote847 = await ScalarIntAsync(connection, transaction,
                "SELECT TOP 1 LoteID FROM Remapeo_Lotes WHERE Alcance LIKE @alcance AND EmployeeID = @employee;",
                ("@alcance", ScopePattern(fixtures.RollbackRunId)), ("@employee", fixtures.EmployeeId));
            Assert.Equal("Abierto", await ScalarStringAsync(connection, transaction,
                "SELECT Estado FROM Remapeo_Lotes WHERE LoteID = @lote;", ("@lote", lote847)));
            Assert.Equal(1, await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_LedgerFinal_Temp WHERE LoteID = @lote AND Tipo = 'Legales_Vencidas' AND Acumuladas = 1;",
                ("@lote", lote847)));
            Assert.Equal(1, await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_Movimientos_Temp WHERE LoteID = @lote AND SourceRecordKey = 'Opening:Suspense';",
                ("@lote", lote847)));

            await transaction.RollbackAsync();
        }
        finally
        {
            await CleanupAsync(admin, fixtures);
        }
    }
    private static VacationOpeningStagingRequest BuildRequest(int runId, int employeeId, int vacationId)
    {
        const string period = "2025-2026";
        const string vinculo = "SYNTHETIC-VINCULO";
        var item = new VacationOpeningCandidateResult(
            EmployeeId: employeeId,
            VinculoLaboralId: vinculo,
            Period: period,
            Bag: VacationMovementBag.Legales,
            Confidence: VacationOpeningConfidence.Alta,
            Status: "Aceptado",
            Reason: null,
            DerechosGenerados: 10m,
            TruncasGeneradas: 1m,
            GoceEfectivo: 2m,
            Compensaciones: 0m,
            ReservasAprobadas: 1m,
            Neto: 9m,
            Suspense: 0m,
            BukBalance: null,
            BukDifference: null,
            PostingKey: $"Opening:{runId}:{employeeId}:{period}:Legales:synthetic",
            SourceHash: new string('A', 64),
            RequiresReview: false,
            IsSuspense: false,
            GoceMacro: 1m,
            GoceSolicitudes: 1m);

        return new VacationOpeningStagingRequest(
            OpeningRunId: runId,
            CutoffDate: new DateOnly(2026, 11, 30),
            Items: [item],
            Assignments:
            [
                new VacationOpeningStageAssignment(
                    employeeId, vacationId, vinculo, period, VacationMovementBag.Legales, 1m),
            ],
            Conventions:
            [
                new VacationOpeningStageConvention(
                    employeeId, vinculo, period, 1m, $"SYNTHETIC-{runId}", new DateOnly(2026, 11, 30)),
            ],
            Actor: "AzureRollbackTest",
            SourceIntegrityOk: true);
    }

    private static async Task<Dictionary<string, int>> OfficialSnapshotAsync(SqlConnection connection)
    {
        // Solo se comparan tablas oficiales que existan en la base de pruebas. Migración 83
        // (Vacaciones_Cierres) puede no estar aplicada y el escritor no debe tocarla de todos modos.
        var candidates = new[]
        {
            "Vacaciones_Movimientos",
            "Vacaciones_LedgerFinal",
            "Solicitud_Asignaciones",
            "Convenios_Acumulacion",
            "Vacaciones_Conciliacion",
        };

        var existing = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT name FROM sys.tables WHERE name IN (" +
                string.Join(", ", candidates.Select((_, index) => $"@t{index}")) + ");";
            for (var index = 0; index < candidates.Length; index++)
                command.Parameters.AddWithValue($"@t{index}", candidates[index]);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) existing.Add(reader.GetString(0));
        }

        var snapshot = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in existing)
            snapshot[table] = await ScalarIntAsync(connection, null, $"SELECT COUNT_BIG(*) FROM {table};");
        return snapshot;
    }

    private static async Task CleanupAsync(SqlConnection connection, Fixtures fixtures)
    {
        foreach (var runId in new[] { fixtures.RunId, fixtures.RollbackRunId })
        {
            var scope = ScopePattern(runId);
            await ExecuteAsync(connection, null,
                "DELETE a FROM Solicitud_Asignaciones_Temp a " +
                "INNER JOIN Remapeo_Lotes l ON l.LoteID = a.LoteID WHERE l.Alcance LIKE @alcance;",
                ("@alcance", scope));
            await ExecuteAsync(connection, null,
                "DELETE c FROM Convenios_Acumulacion_Temp c " +
                "INNER JOIN Remapeo_Lotes l ON l.LoteID = c.LoteID WHERE l.Alcance LIKE @alcance;",
                ("@alcance", scope));
            await ExecuteAsync(connection, null,
                "DELETE x FROM Vacaciones_LedgerFinal_Temp x " +
                "INNER JOIN Remapeo_Lotes l ON l.LoteID = x.LoteID WHERE l.Alcance LIKE @alcance;",
                ("@alcance", scope));
            await ExecuteAsync(connection, null,
                "DELETE x FROM Vacaciones_Movimientos_Temp x " +
                "INNER JOIN Remapeo_Lotes l ON l.LoteID = x.LoteID WHERE l.Alcance LIKE @alcance;",
                ("@alcance", scope));
            await ExecuteAsync(connection, null,
                "DELETE FROM Remapeo_Lotes WHERE Alcance LIKE @alcance;",
                ("@alcance", scope));
        }

        await ExecuteAsync(connection, null,
            "DELETE FROM Solicitudes_Vacaciones WHERE VacationID IN (@vacation1, @vacation2);",
            ("@vacation1", fixtures.VacationId), ("@vacation2", fixtures.RollbackVacationId));
        await ExecuteAsync(connection, null,
            "DELETE FROM Empleados WHERE EmployeeID IN (@employee1, @employee2);",
            ("@employee1", fixtures.EmployeeId), ("@employee2", fixtures.RollbackEmployeeId));
        await ExecuteAsync(connection, null,
            "DELETE FROM Companies WHERE CompanyID = @company;",
            ("@company", fixtures.CompanyId));
    }

    private static void EnsureIsolatedDatabase(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.InitialCatalog)
            || string.Equals(builder.InitialCatalog, "master", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "La conexión debe indicar una base de pruebas aislada, no master.");
        }

        var allowNonTest = string.Equals(
            Environment.GetEnvironmentVariable(AllowNonTestDatabaseVariable), "1", StringComparison.OrdinalIgnoreCase);
        if (allowNonTest) return;

        var name = builder.InitialCatalog;
        if (!name.Contains("test", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("prueba", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("staging", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"La base '{name}' no parece aislada. Usa una base con 'test', 'prueba' o 'staging' en el nombre, " +
                $"o define {AllowNonTestDatabaseVariable}=1 de forma consciente.");
        }
    }

    private static string ScopePattern(int runId) => $"OpeningRun:{runId}|%";

    private static async Task<int> NextFreeRunIdAsync(SqlConnection connection, int? avoid = null)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var candidate = Random.Shared.Next(1_500_000_000, int.MaxValue);
            if (candidate == avoid) continue;

            var exists = await ScalarIntAsync(connection, null,
                "SELECT COUNT_BIG(*) FROM Remapeo_Lotes WHERE Alcance LIKE @alcance;",
                ("@alcance", ScopePattern(candidate)));
            if (exists == 0) return candidate;
        }

        throw new InvalidOperationException("No se pudo generar un OpeningRunId libre para la prueba.");
    }

    private static async Task<int> NextIdAsync(SqlConnection connection, string table, string column)
    {
        var next = await ScalarIntAsync(connection, null,
            $"SELECT ISNULL(MAX({column}), 0) + 1 FROM {table};");
        return next;
    }

    private static async Task<string?> ScalarStringAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        var value = await ScalarAsync(connection, transaction, sql, parameters);
        return value is null || value == DBNull.Value ? null : Convert.ToString(value);
    }
    private static async Task<int> ScalarIntAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        var value = await ScalarAsync(connection, transaction, sql, parameters);
        return Convert.ToInt32(value);
    }

    private static async Task<object?> ScalarAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return await command.ExecuteScalarAsync();
    }

    private static async Task ExecuteAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    private sealed record Fixtures(
        int CompanyId,
        int EmployeeId,
        int VacationId,
        int RollbackEmployeeId,
        int RollbackVacationId,
        int RunId,
        int RollbackRunId);
}

