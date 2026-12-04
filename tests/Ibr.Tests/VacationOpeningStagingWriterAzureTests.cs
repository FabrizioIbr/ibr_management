using System.Data.Common;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;

namespace Ibr.Tests;

public sealed class VacationOpeningStagingWriterAzureTests
{
    /// <summary>
    /// Prueba física manual contra las tablas Temp de Azure SQL. Se deja omitida para no
    /// ejecutar escrituras. Para correrla: definir IBR_OPENING_AZURE_CONNECTION y quitar Skip.
    /// Todo el escenario vive en una transacción que se revierte al final.
    /// </summary>
    [Fact(Skip = "Prueba física manual Azure con rollback controlado. No ejecutar hasta autorización.")]
    public async Task Escritor_Temp_Azure_valida_fk_check_idempotencia_y_rollback()
    {
        var connectionString = Environment.GetEnvironmentVariable("IBR_OPENING_AZURE_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(connectionString),
            "Define IBR_OPENING_AZURE_CONNECTION para la prueba física.");

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        var runId = Random.Shared.Next(1_000_000_000, int.MaxValue);
        try
        {
            var employeeId = await ScalarIntAsync(connection, transaction,
                "SELECT TOP 1 EmployeeID FROM Empleados ORDER BY EmployeeID;");
            Assert.True(employeeId > 0, "No hay empleados en la BD Azure para la prueba.");

            var vacationId = await ScalarIntNullableAsync(connection, transaction,
                "SELECT TOP 1 VacationID FROM Solicitudes_Vacaciones WHERE EmployeeID = @employee ORDER BY VacationID;",
                ("@employee", employeeId));

            var request = BuildRequest(runId, employeeId, vacationId);

            var officialMovementsBefore = await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_Movimientos;");
            var officialLedgerBefore = await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_LedgerFinal;");

            var first = await VacationOpeningStagingWriter.StageCoreAsync(
                request, connection, transaction, CancellationToken.None);
            Assert.True(first.Committed);
            Assert.Equal(1, first.Lotes);

            var loteId = await ScalarIntAsync(connection, transaction,
                "SELECT TOP 1 LoteID FROM Remapeo_Lotes WHERE EmployeeID = @employee AND Alcance LIKE @alcance;",
                ("@employee", employeeId), ("@alcance", $"OpeningRun:{runId}|%"));
            Assert.True(loteId > 0);

            var movementCount = await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_Movimientos_Temp WHERE LoteID = @lote;",
                ("@lote", loteId));
            Assert.True(movementCount >= 4);

            Assert.Equal(1, await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_LedgerFinal_Temp WHERE LoteID = @lote AND OpeningRunId = @run;",
                ("@lote", loteId), ("@run", runId)));

            if (vacationId is not null)
            {
                Assert.Equal(1, await ScalarIntAsync(connection, transaction,
                    "SELECT COUNT_BIG(*) FROM Solicitud_Asignaciones_Temp WHERE LoteID = @lote AND VacationID = @vacation;",
                    ("@lote", loteId), ("@vacation", vacationId.Value)));
            }

            Assert.Equal(1, await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Convenios_Acumulacion_Temp WHERE LoteID = @lote;",
                ("@lote", loteId)));

            // FK: no debe haber movimientos Temp huérfanos de lote o empleado.
            Assert.Equal(0, await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_Movimientos_Temp m " +
                "LEFT JOIN Remapeo_Lotes l ON l.LoteID = m.LoteID " +
                "LEFT JOIN Empleados e ON e.EmployeeID = m.EmployeeID " +
                "WHERE m.LoteID = @lote AND (l.LoteID IS NULL OR e.EmployeeID IS NULL);",
                ("@lote", loteId)));

            // CHECK real: Dias = 0 debe ser rechazado por CK_Mov_Temp_Dias sin tumbar la transacción.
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

            // Idempotencia: mismo run, mismo contenido, sin duplicar filas.
            var movementsBeforeRetry = await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_Movimientos_Temp WHERE LoteID = @lote;", ("@lote", loteId));
            var ledgerBeforeRetry = await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_LedgerFinal_Temp WHERE LoteID = @lote;", ("@lote", loteId));
            var assignmentsBeforeRetry = await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Solicitud_Asignaciones_Temp WHERE LoteID = @lote;", ("@lote", loteId));
            var conventionsBeforeRetry = await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Convenios_Acumulacion_Temp WHERE LoteID = @lote;", ("@lote", loteId));

            await VacationOpeningStagingWriter.StageCoreAsync(
                request, connection, transaction, CancellationToken.None);

            Assert.Equal(movementsBeforeRetry, await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_Movimientos_Temp WHERE LoteID = @lote;", ("@lote", loteId)));
            Assert.Equal(ledgerBeforeRetry, await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_LedgerFinal_Temp WHERE LoteID = @lote;", ("@lote", loteId)));
            Assert.Equal(assignmentsBeforeRetry, await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Solicitud_Asignaciones_Temp WHERE LoteID = @lote;", ("@lote", loteId)));
            Assert.Equal(conventionsBeforeRetry, await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Convenios_Acumulacion_Temp WHERE LoteID = @lote;", ("@lote", loteId)));

            // Ausencia de escrituras oficiales.
            Assert.Equal(officialMovementsBefore, await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_Movimientos;"));
            Assert.Equal(officialLedgerBefore, await ScalarIntAsync(connection, transaction,
                "SELECT COUNT_BIG(*) FROM Vacaciones_LedgerFinal;"));

            // Concurrencia / conflicto de identidad: mismo run con otro corte debe fallar.
            var conflicting = request with { CutoffDate = request.CutoffDate.AddDays(1) };
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                VacationOpeningStagingWriter.StageCoreAsync(
                    conflicting, connection, transaction, CancellationToken.None));
        }
        finally
        {
            await transaction.RollbackAsync();
        }

        Assert.Equal(0, await ScalarIntAsync(connection, null,
            "SELECT COUNT_BIG(*) FROM Remapeo_Lotes WHERE Alcance LIKE @alcance;",
            ("@alcance", $"OpeningRun:{runId}|%")));
    }

    private static VacationOpeningStagingRequest BuildRequest(int runId, int employeeId, int? vacationId)
    {
        const string period = "2025-2026";
        const string vinculo = "AZURE-TEST-VINCULO";
        var sourceHash = new string('A', 64);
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
            PostingKey: $"Opening:{runId}:{employeeId}:{period}:Legales:azure-test",
            SourceHash: sourceHash,
            RequiresReview: false,
            IsSuspense: false,
            GoceMacro: 1m,
            GoceSolicitudes: 1m);

        return new VacationOpeningStagingRequest(
            OpeningRunId: runId,
            CutoffDate: new DateOnly(2026, 11, 30),
            Items: [item],
            Assignments: vacationId is null
                ? []
                :
                [
                    new VacationOpeningStageAssignment(
                        employeeId, vacationId.Value, vinculo, period, VacationMovementBag.Legales, 1m),
                ],
            Conventions:
            [
                new VacationOpeningStageConvention(
                    employeeId, vinculo, period, 1m, $"AZURE-TEST-{runId}", new DateOnly(2026, 11, 30)),
            ],
            Actor: "AzureRollbackTest",
            SourceIntegrityOk: true);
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

    private static async Task<int?> ScalarIntNullableAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        var value = await ScalarAsync(connection, transaction, sql, parameters);
        return value is null || value == DBNull.Value ? null : Convert.ToInt32(value);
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
        SqlTransaction transaction,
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
}

