using System.Data.Common;
using Ibr.Application.Vacations;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Escritor transaccional a las tablas Temp existentes. No toca tablas oficiales.
/// Diseñado para SQL Server; no debe ejecutarse en Azure hasta aprobar la apertura.
/// </summary>
public sealed class VacationOpeningStagingWriter(
    IDbContextFactory<IbrDbContext> dbContextFactory) : IVacationOpeningStagingWriter
{
    public async Task<VacationOpeningStagingResult> StageAsync(
        VacationOpeningStagingRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.SourceIntegrityOk)
            throw new InvalidOperationException(
                "No se permite staging con fuentes incompletas o hashes no coincidentes.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var connection = db.Database.GetDbConnection();
        var dbTransaction = transaction.GetDbTransaction();

        var lotes = new Dictionary<int, int>();
        var movimientos = 0;
        var ledgerRows = 0;
        var assignments = 0;
        var conventions = 0;

        try
        {
            foreach (var employeeGroup in request.Items.GroupBy(item => item.EmployeeId))
            {
                var employeeId = employeeGroup.Key;
                var loteId = await GetOrCreateLoteAsync(
                    connection, dbTransaction, employeeId, request, cancellationToken);
                lotes[employeeId] = loteId;

                foreach (var item in employeeGroup)
                {
                    foreach (var component in Components(item))
                    {
                        if (component.Days == 0m) continue;

                        await InsertMovementAsync(connection, dbTransaction, loteId, item,
                            component.Component, component.Type, component.Bag, component.Period,
                            component.Days, request, cancellationToken);
                        movimientos++;
                    }

                    await InsertLedgerAsync(connection, dbTransaction, loteId, item, request, cancellationToken);
                    ledgerRows++;

                    if (item.Suspense != 0m)
                    {
                        await InsertMovementAsync(connection, dbTransaction, loteId, item,
                            "Suspense", "Compensacion", "Legales", "PENDIENTE_ASIGNACION",
                            -item.Suspense, request, cancellationToken);
                        movimientos++;
                    }
                }
            }

            foreach (var assignment in request.Assignments ?? [])
            {
                if (!lotes.TryGetValue(assignment.EmployeeId, out var loteId)) continue;
                var movementId = await FindGoceMovementAsync(connection, dbTransaction, loteId,
                    assignment.EmployeeId, assignment.Period, cancellationToken);
                if (movementId is null) continue;

                await InsertAssignmentAsync(connection, dbTransaction, loteId, movementId.Value,
                    assignment, cancellationToken);
                assignments++;
            }

            foreach (var convention in request.Conventions ?? [])
            {
                if (!lotes.TryGetValue(convention.EmployeeId, out var loteId)) continue;
                await InsertConventionAsync(connection, dbTransaction, loteId, convention, cancellationToken);
                conventions++;
            }

            await transaction.CommitAsync(cancellationToken);
            return new VacationOpeningStagingResult(lotes.Count, movimientos, ledgerRows, assignments, conventions, true);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private static IEnumerable<(string Component, string Type, string Bag, string Period, decimal Days)> Components(
        VacationOpeningCandidateResult item)
    {
        yield return ("Derechos", "Devengo", item.Bag, item.Period, item.DerechosGenerados);
        yield return ("Truncas", "Truncas", "Truncas", item.Period, item.TruncasGeneradas);
        yield return ("Goce", "Goce", item.Bag, item.Period, -item.GoceEfectivo);
        yield return ("Compensaciones", "Compensacion", "Legales", item.Period, -item.Compensaciones);
    }

    private static async Task<int> GetOrCreateLoteAsync(
        DbConnection connection,
        DbTransaction transaction,
        int employeeId,
        VacationOpeningStagingRequest request,
        CancellationToken cancellationToken)
    {
        var alcance = $"OpeningRun:{request.OpeningRunId}";
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText =
                "SELECT TOP 1 LoteID FROM Remapeo_Lotes WHERE EmployeeID = @employee AND Alcance = @alcance AND Estado = 'Abierto';";
            Add(select, "@employee", employeeId);
            Add(select, "@alcance", alcance);
            var existing = await select.ExecuteScalarAsync(cancellationToken);
            if (existing is not null && existing != DBNull.Value)
                return Convert.ToInt32(existing);
        }

        await using (var openLote = connection.CreateCommand())
        {
            openLote.Transaction = transaction;
            openLote.CommandText =
                "SELECT TOP 1 Alcance FROM Remapeo_Lotes WHERE EmployeeID = @employee AND Estado = 'Abierto';";
            Add(openLote, "@employee", employeeId);
            var other = await openLote.ExecuteScalarAsync(cancellationToken);
            if (other is not null && other != DBNull.Value
                && !string.Equals(Convert.ToString(other), alcance, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"El empleado {employeeId} ya tiene un lote abierto de otra corrida: {other}.");
            }
        }

        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText =
            "INSERT INTO Remapeo_Lotes (EmployeeID, Estado, Politica, Alcance, Huella, IniciadoPor, IniciadoEl) " +
            "OUTPUT INSERTED.LoteID VALUES (@employee, 'Abierto', 'False', @alcance, @huella, @actor, SYSUTCDATETIME());";
        Add(insert, "@employee", employeeId);
        Add(insert, "@alcance", alcance);
        Add(insert, "@huella", request.Items.First(item => item.EmployeeId == employeeId).SourceHash);
        Add(insert, "@actor", request.Actor);
        return Convert.ToInt32(await insert.ExecuteScalarAsync(cancellationToken));
    }

    private static async Task InsertMovementAsync(
        DbConnection connection,
        DbTransaction transaction,
        int loteId,
        VacationOpeningCandidateResult item,
        string component,
        string type,
        string bag,
        string period,
        decimal days,
        VacationOpeningStagingRequest request,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "IF NOT EXISTS (SELECT 1 FROM Vacaciones_Movimientos_Temp WHERE PostingKey = @posting) " +
            "INSERT INTO Vacaciones_Movimientos_Temp " +
            "(LoteID, EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias, ReferenciaTipo, ReferenciaID, " +
            " EstadoTemp, MovimientoOficialID, VinculoLaboralId, EarningPeriodId, PostingKey, ReversalOfMovementId, " +
            " SourceSystem, SourceRecordKey, SourceHash, OpeningRunId, Confianza, EstadoRevision) " +
            "VALUES (@lote, @employee, @type, @bag, @period, @date, @days, 'Apertura', NULL, 'Borrador', NULL, " +
            " @vinculo, @earning, @posting, NULL, 'Opening', @component, @hash, @run, @confidence, @review);";
        Add(command, "@lote", loteId);
        Add(command, "@employee", item.EmployeeId);
        Add(command, "@type", type);
        Add(command, "@bag", bag);
        Add(command, "@period", period);
        Add(command, "@date", request.CutoffDate.ToDateTime(TimeOnly.MinValue));
        Add(command, "@days", days);
        Add(command, "@vinculo", item.VinculoLaboralId);
        Add(command, "@earning", item.Period);
        Add(command, "@posting", $"{item.PostingKey}:{component}");
        Add(command, "@component", $"Opening:{component}");
        Add(command, "@hash", item.SourceHash);
        Add(command, "@run", request.OpeningRunId);
        Add(command, "@confidence", item.Confidence);
        Add(command, "@review", item.RequiresReview ? "Revision" : "Aprobado");
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task InsertLedgerAsync(
        DbConnection connection,
        DbTransaction transaction,
        int loteId,
        VacationOpeningCandidateResult item,
        VacationOpeningStagingRequest request,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "IF NOT EXISTS (SELECT 1 FROM Vacaciones_LedgerFinal_Temp " +
            "WHERE LoteID = @lote AND EmployeeID = @employee AND Periodo = @period AND Tipo = 'Legales') " +
            "INSERT INTO Vacaciones_LedgerFinal_Temp " +
            "(LoteID, EmployeeID, Periodo, InicioPeriodo, FinPeriodo, MaximoGoce, Tipo, Ganadas, Tomadas, " +
            " Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas, SaldoPendiente, EstadoTemp, CalculadoEl, " +
            " VinculoLaboralId, EarningPeriodId, OpeningRunId, SourceHash, Confianza, ReservasAprobadas, Suspense) " +
            "VALUES (@lote, @employee, @period, NULL, NULL, NULL, 'Legales', @ganadas, @tomadas, @compensadas, " +
            " 0, 0, @truncas, 0, @saldo, 'Borrador', SYSUTCDATETIME(), @vinculo, @earning, @run, @hash, @confidence, " +
            " @reservas, @suspense);";
        Add(command, "@lote", loteId);
        Add(command, "@employee", item.EmployeeId);
        Add(command, "@period", item.Period);
        Add(command, "@ganadas", item.DerechosGenerados);
        Add(command, "@tomadas", item.GoceEfectivo);
        Add(command, "@compensadas", item.Compensaciones);
        Add(command, "@truncas", item.TruncasGeneradas);
        Add(command, "@saldo", item.Neto);
        Add(command, "@vinculo", item.VinculoLaboralId);
        Add(command, "@earning", item.Period);
        Add(command, "@run", request.OpeningRunId);
        Add(command, "@hash", item.SourceHash);
        Add(command, "@confidence", item.Confidence);
        Add(command, "@reservas", item.ReservasAprobadas);
        Add(command, "@suspense", item.Suspense);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<int?> FindGoceMovementAsync(
        DbConnection connection,
        DbTransaction transaction,
        int loteId,
        int employeeId,
        string period,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT TOP 1 TempMovimientoID FROM Vacaciones_Movimientos_Temp " +
            "WHERE LoteID = @lote AND EmployeeID = @employee AND Periodo = @period AND TipoMovimiento = 'Goce' " +
            "ORDER BY TempMovimientoID DESC;";
        Add(command, "@lote", loteId);
        Add(command, "@employee", employeeId);
        Add(command, "@period", period);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null || value == DBNull.Value ? null : Convert.ToInt32(value);
    }

    private static async Task InsertAssignmentAsync(
        DbConnection connection,
        DbTransaction transaction,
        int loteId,
        int movementId,
        VacationOpeningStageAssignment assignment,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "IF NOT EXISTS (SELECT 1 FROM Solicitud_Asignaciones_Temp " +
            "WHERE LoteID = @lote AND VacationID = @vacation AND TempMovimientoID = @movement " +
            "AND Bolsa = @bag AND Periodo = @period) " +
            "INSERT INTO Solicitud_Asignaciones_Temp " +
            "(LoteID, VacationID, TempMovimientoID, Bolsa, Periodo, Dias, Politica, EstadoTemp, VinculoLaboralId, EarningPeriodId) " +
            "VALUES (@lote, @vacation, @movement, @bag, @period, @days, NULL, 'Borrador', @vinculo, @earning);";
        Add(command, "@lote", loteId);
        Add(command, "@vacation", assignment.VacationId);
        Add(command, "@movement", movementId);
        Add(command, "@bag", assignment.Bag);
        Add(command, "@period", assignment.Period);
        Add(command, "@days", assignment.Days);
        Add(command, "@vinculo", assignment.VinculoLaboralId);
        Add(command, "@earning", assignment.Period);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task InsertConventionAsync(
        DbConnection connection,
        DbTransaction transaction,
        int loteId,
        VacationOpeningStageConvention convention,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "IF NOT EXISTS (SELECT 1 FROM Convenios_Acumulacion_Temp " +
            "WHERE LoteID = @lote AND EmployeeID = @employee AND PeriodoAcumulado = @period) " +
            "INSERT INTO Convenios_Acumulacion_Temp " +
            "(LoteID, EmployeeID, PeriodoAcumulado, DiasAcumulados, FechaDocumento, NumeroDocumentoLegal, Estado, " +
            " DocumentoSubidoBuk, DocumentoFirmado, TempMovimientoID, MovimientoOficialID, EstadoTemp, VinculoLaboralId) " +
            "VALUES (@lote, @employee, @period, @days, @date, @document, 'Activo', 0, 0, NULL, NULL, 'Borrador', @vinculo);";
        Add(command, "@lote", loteId);
        Add(command, "@employee", convention.EmployeeId);
        Add(command, "@period", convention.Period);
        Add(command, "@days", convention.Days);
        Add(command, "@date", convention.DocumentDate.ToDateTime(TimeOnly.MinValue));
        Add(command, "@document", convention.DocumentNumber);
        Add(command, "@vinculo", convention.VinculoLaboralId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}