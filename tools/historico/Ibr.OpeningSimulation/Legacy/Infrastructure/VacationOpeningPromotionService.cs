using System.Data;
using System.Data.Common;
using Ibr.Application.Vacations;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Promueve una corrida Temp validada al Ledger oficial V2 en una única transacción.
/// No borra históricos: anula/versiona y deja trazabilidad de cada fila reemplazada para
/// que el rollback restaure únicamente lo tocado por esta apertura.
/// </summary>
public sealed class VacationOpeningPromotionService(
    IDbContextFactory<IbrDbContext> dbContextFactory) : IVacationOpeningPromotionService
{
    public async Task<VacationOpeningPromotionResult> PromoteAsync(
        int openingRunId,
        DateOnly cutoffDate,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (openingRunId <= 0) return Fail("OpeningRunId inválido.");
        if (string.IsNullOrWhiteSpace(actor)) return Fail("La promoción exige actor.");

        var prefix = $"OpeningRun:{openingRunId}|%";
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var connection = db.Database.GetDbConnection();
        var dbTransaction = transaction.GetDbTransaction();

        try
        {
            var existing = await ScalarAsync(connection, dbTransaction,
                "SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos WHERE OpeningRunId = @run AND SourceSystem = 'Opening' AND Estado = 'Vigente';",
                P("@run", openingRunId));
            if (existing > 0)
                return Fail($"La corrida {openingRunId} ya fue promovida; no se duplica.");

            var tempEmployees = await ScalarAsync(connection, dbTransaction,
                "SELECT COUNT(DISTINCT EmployeeID) FROM dbo.Vacaciones_LedgerFinal_Temp WHERE OpeningRunId = @run;",
                P("@run", openingRunId));
            var stagingLotes = await ScalarAsync(connection, dbTransaction,
                "SELECT COUNT(*) FROM dbo.Remapeo_Lotes WHERE Alcance LIKE @prefix AND Estado = 'Abierto';",
                P("@prefix", prefix));
            if (tempEmployees <= 0)
                return Fail($"La corrida {openingRunId} no tiene Ledger Temp.");
            // La aprobación es del lote completo (todos los lotes Abierto). El EstadoTemp
            // individual (Borrador/Aprobado/Revisado) no se eleva ni se certifica aquí.
            if (stagingLotes != tempEmployees)
                return Fail($"La corrida {openingRunId} no tiene un lote Abierto por cada empleado.");

            var postCutoffBuk = await ScalarAsync(connection, dbTransaction,
                "SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos " +
                "WHERE Estado = 'Vigente' AND SourceSystem IN ('BUK', 'BukLedger') " +
                "AND (Fecha > @cutoff OR CreadoEl > @cutoff) AND EmployeeID IN " +
                "(SELECT DISTINCT EmployeeID FROM dbo.Vacaciones_LedgerFinal_Temp WHERE OpeningRunId = @run);",
                P("@run", openingRunId), P("@cutoff", cutoffDate.ToDateTime(TimeOnly.MinValue)));
            if (postCutoffBuk > 0)
                return Fail($"La corrida {openingRunId} tiene {postCutoffBuk} movimientos Buk posteriores al corte; " +
                            "deben conciliarse antes de promover.");

            var expectedComponentMovements = await ScalarAsync(connection, dbTransaction,
                "SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos_Temp " +
                "WHERE OpeningRunId = @run AND SourceRecordKey <> 'Opening:Goce';",
                P("@run", openingRunId));
            var expectedGoceMovements = await ScalarAsync(connection, dbTransaction,
                "SELECT COUNT(DISTINCT a.VacationID) FROM dbo.Solicitud_Asignaciones_Temp a " +
                "INNER JOIN dbo.Remapeo_Lotes l ON l.LoteID = a.LoteID " +
                "WHERE l.Alcance LIKE @prefix;",
                P("@prefix", prefix));
            var expectedMovements = expectedComponentMovements + expectedGoceMovements;
            var expectedLedger = await ScalarAsync(connection, dbTransaction,
                "SELECT COUNT(*) FROM dbo.Vacaciones_LedgerFinal_Temp WHERE OpeningRunId = @run;",
                P("@run", openingRunId));
            var expectedAssignments = await ScalarAsync(connection, dbTransaction,
                "SELECT COUNT(*) FROM dbo.Solicitud_Asignaciones_Temp a " +
                "INNER JOIN dbo.Remapeo_Lotes l ON l.LoteID = a.LoteID WHERE l.Alcance LIKE @prefix;",
                P("@prefix", prefix));

            var reason = $"Apertura oficial {openingRunId}";
            await ExecuteAsync(connection, dbTransaction,
                "INSERT INTO dbo.Vacaciones_Apertura_Reemplazos (OpeningRunId, MovimientoID, Tipo) " +
                "SELECT @run, m.MovimientoID, 'Movimiento' FROM dbo.Vacaciones_Movimientos m " +
                "WHERE m.Estado = 'Vigente' AND m.EmployeeID IN " +
                "(SELECT DISTINCT EmployeeID FROM dbo.Vacaciones_LedgerFinal_Temp WHERE OpeningRunId = @run) " +
                "AND NOT EXISTS (SELECT 1 FROM dbo.Vacaciones_Apertura_Reemplazos r " +
                "                WHERE r.OpeningRunId = @run AND r.MovimientoID = m.MovimientoID);",
                P("@run", openingRunId));
            await ExecuteAsync(connection, dbTransaction,
                "INSERT INTO dbo.Vacaciones_Apertura_Reemplazos (OpeningRunId, LedgerID, Tipo) " +
                "SELECT @run, l.LedgerID, 'Ledger' FROM dbo.Vacaciones_LedgerFinal l " +
                "WHERE l.EsVigente = 1 AND l.EmployeeID IN " +
                "(SELECT DISTINCT EmployeeID FROM dbo.Vacaciones_LedgerFinal_Temp WHERE OpeningRunId = @run) " +
                "AND NOT EXISTS (SELECT 1 FROM dbo.Vacaciones_Apertura_Reemplazos r " +
                "                WHERE r.OpeningRunId = @run AND r.LedgerID = l.LedgerID);",
                P("@run", openingRunId));

            var annulled = await ExecuteAsync(connection, dbTransaction,
                "UPDATE dbo.Vacaciones_Movimientos SET Estado = 'Anulado', AnuladoPor = @actor, " +
                "AnuladoEl = SYSUTCDATETIME(), MotivoAnulacion = @reason " +
                "WHERE Estado = 'Vigente' AND EmployeeID IN " +
                "(SELECT DISTINCT EmployeeID FROM dbo.Vacaciones_LedgerFinal_Temp WHERE OpeningRunId = @run);",
                P("@actor", actor), P("@reason", reason), P("@run", openingRunId));
            var closedLedger = await ExecuteAsync(connection, dbTransaction,
                "UPDATE dbo.Vacaciones_LedgerFinal SET EsVigente = 0 " +
                "WHERE EsVigente = 1 AND EmployeeID IN " +
                "(SELECT DISTINCT EmployeeID FROM dbo.Vacaciones_LedgerFinal_Temp WHERE OpeningRunId = @run);",
                P("@run", openingRunId));

            var ledgerInserted = await ExecuteAsync(connection, dbTransaction,
                "INSERT INTO dbo.Vacaciones_LedgerFinal " +
                "(EmployeeID, Periodo, InicioPeriodo, FinPeriodo, MaximoGoce, Tipo, Ganadas, Tomadas, Compensadas, " +
                " Adelantadas, Vencidas, Truncas, Acumuladas, SaldoPendiente, LoteOrigen, CalculadoEl, EsVigente, " +
                " VinculoLaboralId, EarningPeriodId, OpeningRunId, ReservasAprobadas, Suspense, Confianza) " +
                "SELECT EmployeeID, Periodo, NULL, NULL, NULL, Tipo, Ganadas, Tomadas, Compensadas, 0, 0, Truncas, " +
                " Acumuladas, SaldoPendiente, NULL, SYSUTCDATETIME(), 1, VinculoLaboralId, EarningPeriodId, " +
                " OpeningRunId, ReservasAprobadas, Suspense, Confianza " +
                "FROM dbo.Vacaciones_LedgerFinal_Temp WHERE OpeningRunId = @run;",
                P("@run", openingRunId));

            var movementsInserted = await ExecuteAsync(connection, dbTransaction,
                "INSERT INTO dbo.Vacaciones_Movimientos " +
                "(EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias, ReferenciaTipo, ReferenciaID, Motivo, " +
                " Estado, CreadoPor, CreadoEl, VinculoLaboralId, EarningPeriodId, PostingKey, SourceSystem, " +
                " SourceRecordKey, SourceHash, OpeningRunId, Confianza, EstadoRevision) " +
                "SELECT EmployeeID, " +
                " CASE WHEN SourceRecordKey = 'Opening:Suspense' THEN 'Compensacion' ELSE 'Ajuste' END, " +
                " CASE WHEN SourceRecordKey = 'Opening:Suspense' THEN 'Legales' ELSE Bolsa END, " +
                " CASE WHEN SourceRecordKey = 'Opening:Suspense' THEN NULL ELSE Periodo END, " +
                " Fecha, Dias, 'Apertura', NULL, @reason, 'Vigente', @actor, SYSUTCDATETIME(), VinculoLaboralId, " +
                " EarningPeriodId, PostingKey, 'Opening', SourceRecordKey, SourceHash, OpeningRunId, Confianza, " +
                " CASE WHEN Confianza = 'Baja' THEN 'Revision' " +
                "      WHEN EstadoRevision IN ('Aprobado', 'Revision') THEN EstadoRevision " +
                "      ELSE 'Aprobado' END " +
                "FROM dbo.Vacaciones_Movimientos_Temp " +
                "WHERE OpeningRunId = @run AND SourceRecordKey <> 'Opening:Goce';",
                P("@run", openingRunId), P("@actor", actor), P("@reason", reason));

            var goceInserted = await ExecuteAsync(connection, dbTransaction,
                "INSERT INTO dbo.Vacaciones_Movimientos " +
                "(EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias, ReferenciaTipo, ReferenciaID, Motivo, " +
                " Estado, CreadoPor, CreadoEl, VinculoLaboralId, EarningPeriodId, PostingKey, SourceSystem, " +
                " SourceRecordKey, SourceHash, OpeningRunId, Confianza, EstadoRevision) " +
                "SELECT a.EmployeeID, 'Goce', NULL, NULL, @cutoff, -SUM(a.Dias), 'Solicitud', a.VacationID, @reason, " +
                " 'Vigente', @actor, SYSUTCDATETIME(), MAX(a.VinculoLaboralId), MAX(a.EarningPeriodId), " +
                " CONCAT('Opening', @run, ':Goce:', a.VacationID), 'Opening', 'Opening:GoceSolicitud', NULL, @run, " +
                " (SELECT TOP 1 t.Confianza FROM dbo.Vacaciones_LedgerFinal_Temp t " +
                "  WHERE t.OpeningRunId = @run AND t.EmployeeID = a.EmployeeID), " +
                " CASE WHEN EXISTS (SELECT 1 FROM dbo.Vacaciones_LedgerFinal_Temp t " +
                "  WHERE t.OpeningRunId = @run AND t.EmployeeID = a.EmployeeID AND t.Confianza = 'Baja') " +
                "  THEN 'Revision' ELSE 'Aprobado' END " +
                "FROM (SELECT a.VacationID, l.EmployeeID, a.Dias, a.VinculoLaboralId, a.EarningPeriodId " +
                "      FROM dbo.Solicitud_Asignaciones_Temp a " +
                "      INNER JOIN dbo.Remapeo_Lotes l ON l.LoteID = a.LoteID " +
                "      WHERE l.Alcance LIKE @prefix) a " +
                "GROUP BY a.EmployeeID, a.VacationID;",
                P("@prefix", prefix), P("@run", openingRunId), P("@cutoff", cutoffDate.ToDateTime(TimeOnly.MinValue)),
                P("@actor", actor), P("@reason", reason));
            movementsInserted += goceInserted;

            var assignmentsInserted = await ExecuteAsync(connection, dbTransaction,
                "INSERT INTO dbo.Solicitud_Asignaciones " +
                "(VacationID, MovimientoID, Bolsa, Periodo, Dias, CreadoEl, VinculoLaboralId, EarningPeriodId) " +
                "SELECT a.VacationID, m.MovimientoID, a.Bolsa, a.Periodo, a.Dias, SYSUTCDATETIME(), " +
                " a.VinculoLaboralId, a.EarningPeriodId " +
                "FROM dbo.Solicitud_Asignaciones_Temp a " +
                "INNER JOIN dbo.Remapeo_Lotes l ON l.LoteID = a.LoteID " +
                "INNER JOIN dbo.Vacaciones_Movimientos m ON m.PostingKey = CONCAT('Opening', @run, ':Goce:', a.VacationID) " +
                "WHERE l.Alcance LIKE @prefix AND m.OpeningRunId = @run;",
                P("@prefix", prefix), P("@run", openingRunId));

            var actualMovements = await ScalarAsync(connection, dbTransaction,
                "SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos " +
                "WHERE OpeningRunId = @run AND SourceSystem = 'Opening' AND Estado = 'Vigente';",
                P("@run", openingRunId));
            var actualLedger = await ScalarAsync(connection, dbTransaction,
                "SELECT COUNT(*) FROM dbo.Vacaciones_LedgerFinal " +
                "WHERE OpeningRunId = @run AND EsVigente = 1;",
                P("@run", openingRunId));
            var actualAssignments = await ScalarAsync(connection, dbTransaction,
                "SELECT COUNT(*) FROM dbo.Solicitud_Asignaciones a " +
                "INNER JOIN dbo.Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID " +
                "WHERE m.OpeningRunId = @run;",
                P("@run", openingRunId));

            if (actualMovements != expectedMovements
                || actualLedger != expectedLedger
                || actualAssignments != expectedAssignments)
            {
                throw new InvalidOperationException(
                    $"Promoción incompleta de la corrida {openingRunId}: " +
                    $"movimientos {actualMovements}/{expectedMovements}, " +
                    $"ledger {actualLedger}/{expectedLedger}, " +
                    $"asignaciones {actualAssignments}/{expectedAssignments}. Se revierte la transacción.");
            }

            await ExecuteAsync(connection, dbTransaction,
                "UPDATE dbo.Remapeo_Lotes SET Estado = 'Promovido', CerradoEl = SYSUTCDATETIME() " +
                "WHERE Alcance LIKE @prefix AND Estado = 'Abierto';",
                P("@prefix", prefix));

            await transaction.CommitAsync(cancellationToken);
            return new VacationOpeningPromotionResult(
                true, null, tempEmployees, movementsInserted, ledgerInserted, assignmentsInserted,
                annulled, closedLedger);
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Fail(exception.Message);
        }
    }

    public async Task<VacationOpeningPromotionResult> RollbackAsync(
        int openingRunId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (openingRunId <= 0) return Fail("OpeningRunId inválido.");
        var prefix = $"OpeningRun:{openingRunId}|%";
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var connection = db.Database.GetDbConnection();
        var dbTransaction = transaction.GetDbTransaction();

        try
        {
            var traces = await ScalarAsync(connection, dbTransaction,
                "SELECT COUNT(*) FROM dbo.Vacaciones_Apertura_Reemplazos WHERE OpeningRunId = @run;",
                P("@run", openingRunId));
            if (traces == 0)
                return Fail($"La corrida {openingRunId} no tiene trazabilidad de promoción para revertir.");

            var newMovements = await ExecuteAsync(connection, dbTransaction,
                "UPDATE dbo.Vacaciones_Movimientos SET Estado = 'Anulado', AnuladoPor = @actor, " +
                "AnuladoEl = SYSUTCDATETIME(), MotivoAnulacion = 'Rollback apertura oficial' " +
                "WHERE OpeningRunId = @run AND SourceSystem = 'Opening' AND Estado = 'Vigente';",
                P("@actor", actor), P("@run", openingRunId));
            await ExecuteAsync(connection, dbTransaction,
                "UPDATE dbo.Vacaciones_LedgerFinal SET EsVigente = 0 WHERE OpeningRunId = @run AND EsVigente = 1;",
                P("@run", openingRunId));

            var restoredMovements = await ExecuteAsync(connection, dbTransaction,
                "UPDATE m SET m.Estado = 'Vigente', m.AnuladoPor = NULL, m.AnuladoEl = NULL, m.MotivoAnulacion = NULL " +
                "FROM dbo.Vacaciones_Movimientos m " +
                "INNER JOIN dbo.Vacaciones_Apertura_Reemplazos r ON r.MovimientoID = m.MovimientoID " +
                "WHERE r.OpeningRunId = @run AND r.Tipo = 'Movimiento';",
                P("@run", openingRunId));
            var restoredLedger = await ExecuteAsync(connection, dbTransaction,
                "UPDATE l SET l.EsVigente = 1 " +
                "FROM dbo.Vacaciones_LedgerFinal l " +
                "INNER JOIN dbo.Vacaciones_Apertura_Reemplazos r ON r.LedgerID = l.LedgerID " +
                "WHERE r.OpeningRunId = @run AND r.Tipo = 'Ledger';",
                P("@run", openingRunId));

            await ExecuteAsync(connection, dbTransaction,
                "UPDATE dbo.Remapeo_Lotes SET Estado = 'Abierto', CerradoEl = NULL " +
                "WHERE Alcance LIKE @prefix AND Estado = 'Promovido';",
                P("@prefix", prefix));

            await transaction.CommitAsync(cancellationToken);
            return new VacationOpeningPromotionResult(
                true, null, 0, newMovements, 0, 0, restoredMovements, restoredLedger);
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Fail(exception.Message);
        }
    }

    private static (string Name, object Value) P(string name, object value) => (name, value);

    private static VacationOpeningPromotionResult Fail(string error) =>
        new(false, error, 0, 0, 0, 0, 0, 0);

    private static async Task<int> ExecuteAsync(
        DbConnection connection,
        DbTransaction transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            Add(command, name, value);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> ScalarAsync(
        DbConnection connection,
        DbTransaction transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            Add(command, name, value);
        var scalar = await command.ExecuteScalarAsync();
        return scalar is null || scalar == DBNull.Value ? 0 : Convert.ToInt32(scalar);
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
