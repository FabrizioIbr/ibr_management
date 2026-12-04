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

        var contentHash = VacationOpeningLoteIdentity.ComputeContentHash(request);
        var scope = VacationOpeningLoteIdentity.BuildScope(request.OpeningRunId, request.CutoffDate);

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
                    connection, dbTransaction, employeeId, request, scope, contentHash, cancellationToken);
                lotes[employeeId] = loteId;

                foreach (var item in employeeGroup)
                {
                    if (item.IsSuspense)
                    {
                        if (item.Suspense != 0m
                            && await InsertMovementAsync(connection, dbTransaction, loteId, item,
                                "Suspense", "Compensacion", "Legales", null,
                                -item.Suspense, request, cancellationToken))
                        {
                            movimientos++;
                        }

                        continue;
                    }

                    foreach (var component in Components(item))
                    {
                        if (component.Days == 0m) continue;

                        if (await InsertMovementAsync(connection, dbTransaction, loteId, item,
                                component.Component, component.Type, component.Bag, component.Period,
                                component.Days, request, cancellationToken))
                        {
                            movimientos++;
                        }
                    }

                    if (await InsertLedgerAsync(connection, dbTransaction, loteId, item, request, cancellationToken))
                        ledgerRows++;
                }
            }

            foreach (var assignment in request.Assignments ?? [])
            {
                if (!lotes.TryGetValue(assignment.EmployeeId, out var loteId))
                    throw new InvalidOperationException(
                        $"La asignación de la solicitud {assignment.VacationId} no tiene lote para el empleado {assignment.EmployeeId}.");

                var movementId = await FindGoceMovementAsync(connection, dbTransaction, loteId,
                    assignment.EmployeeId, assignment.Period, cancellationToken);
                if (movementId is null)
                    throw new InvalidOperationException(
                        $"La asignación de la solicitud {assignment.VacationId} no encuentra movimiento Goce " +
                        $"para el empleado {assignment.EmployeeId}, período {assignment.Period}.");

                if (await InsertAssignmentAsync(connection, dbTransaction, loteId, movementId.Value,
                        assignment, cancellationToken))
                {
                    assignments++;
                }
            }

            foreach (var convention in request.Conventions ?? [])
            {
                if (!lotes.TryGetValue(convention.EmployeeId, out var loteId)) continue;
                if (await InsertConventionAsync(connection, dbTransaction, loteId, convention, cancellationToken))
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
        if (item.GoceMacro != 0m)
            yield return ("GoceMacro", "Goce", item.Bag, item.Period, -item.GoceMacro);
        var goceAsignable = item.GoceSolicitudes != 0m
            ? item.GoceSolicitudes
            : item.GoceEfectivo - item.GoceMacro;
        if (goceAsignable != 0m)
            yield return ("Goce", "Goce", item.Bag, item.Period, -goceAsignable);
        yield return ("Compensaciones", "Compensacion", "Legales", item.Period, -item.Compensaciones);
    }

    private static async Task<int> GetOrCreateLoteAsync(
        DbConnection connection,
        DbTransaction transaction,
        int employeeId,
        VacationOpeningStagingRequest request,
        string scope,
        string contentHash,
        CancellationToken cancellationToken)
    {
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText =
                "SELECT TOP 1 LoteID, Estado, Huella FROM Remapeo_Lotes " +
                "WHERE EmployeeID = @employee AND Alcance = @alcance ORDER BY LoteID DESC;";
            Add(select, "@employee", employeeId);
            Add(select, "@alcance", scope);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var loteId = reader.GetInt32(0);
                var estado = reader.IsDBNull(1) ? null : reader.GetString(1);
                var huella = reader.IsDBNull(2) ? null : reader.GetString(2);
                var decision = VacationOpeningLoteIdentity.Resolve(huella, contentHash, estado);
                switch (decision.Kind)
                {
                    case VacationOpeningLoteDecisionKind.Reuse:
                        return loteId;
                    case VacationOpeningLoteDecisionKind.Create:
                        await using (var update = connection.CreateCommand())
                        {
                            update.Transaction = transaction;
                            update.CommandText =
                                "UPDATE Remapeo_Lotes SET Huella = @huella WHERE LoteID = @lote AND Huella IS NULL;";
                            Add(update, "@huella", contentHash);
                            Add(update, "@lote", loteId);
                            await update.ExecuteNonQueryAsync(cancellationToken);
                        }

                        return loteId;
                    default:
                        throw new InvalidOperationException(
                            $"Corrida {request.OpeningRunId}, empleado {employeeId}: {decision.Reason}");
                }
            }
        }

        await using (var openLote = connection.CreateCommand())
        {
            openLote.Transaction = transaction;
            openLote.CommandText =
                "SELECT TOP 1 Alcance FROM Remapeo_Lotes WHERE EmployeeID = @employee AND Estado = 'Abierto';";
            Add(openLote, "@employee", employeeId);
            var other = await openLote.ExecuteScalarAsync(cancellationToken);
            if (other is not null && other != DBNull.Value
                && !string.Equals(Convert.ToString(other), scope, StringComparison.OrdinalIgnoreCase))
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
        Add(insert, "@alcance", scope);
        Add(insert, "@huella", contentHash);
        Add(insert, "@actor", request.Actor);
        return Convert.ToInt32(await insert.ExecuteScalarAsync(cancellationToken));
    }

    private static async Task<bool> InsertMovementAsync(
        DbConnection connection,
        DbTransaction transaction,
        int loteId,
        VacationOpeningCandidateResult item,
        string component,
        string type,
        string bag,
        string? period,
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
        Add(command, "@earning", period);
        Add(command, "@posting", $"{item.PostingKey}:{component}");
        Add(command, "@component", $"Opening:{component}");
        Add(command, "@hash", item.SourceHash);
        Add(command, "@run", request.OpeningRunId);
        Add(command, "@confidence", item.Confidence);
        Add(command, "@review", item.RequiresReview ? "Revision" : "Aprobado");
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    private static async Task<bool> InsertLedgerAsync(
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
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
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
            "AND SourceRecordKey = 'Opening:Goce' ORDER BY TempMovimientoID DESC;";
        Add(command, "@lote", loteId);
        Add(command, "@employee", employeeId);
        Add(command, "@period", period);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null || value == DBNull.Value ? null : Convert.ToInt32(value);
    }

    private static async Task<bool> InsertAssignmentAsync(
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
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    private static async Task<bool> InsertConventionAsync(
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
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}