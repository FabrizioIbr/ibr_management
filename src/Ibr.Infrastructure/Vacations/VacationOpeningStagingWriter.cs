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

        try
        {
            var result = await StageCoreAsync(
                request,
                db.Database.GetDbConnection(),
                transaction.GetDbTransaction(),
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    /// <summary>
    /// Núcleo transaccional reutilizable por la prueba física de Azure con rollback controlado.
    /// No confirma ni revierte la transacción recibida.
    /// </summary>
    internal static async Task<VacationOpeningStagingResult> StageCoreAsync(
        VacationOpeningStagingRequest request,
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);

        if (!request.SourceIntegrityOk)
            throw new InvalidOperationException(
                "No se permite staging con fuentes incompletas o hashes no coincidentes.");

        await AcquireRunLockAsync(connection, transaction, request.OpeningRunId, cancellationToken);

        var scope = VacationOpeningLoteIdentity.BuildScope(request.OpeningRunId, request.CutoffDate);
        var contentHash = VacationOpeningLoteIdentity.ComputeContentHash(request);
        var existingLotes = await LoadRunLotesAsync(
            connection, transaction, request.OpeningRunId, cancellationToken);
        var sameRun = existingLotes.Count > 0;

        var existingByEmployee = new Dictionary<int, ExistingLote>();
        foreach (var lote in existingLotes)
        {
            var decision = VacationOpeningLoteIdentity.ResolveRun(
                lote.Alcance, lote.Huella, scope, contentHash, lote.Estado);
            if (decision.Kind is VacationOpeningLoteDecisionKind.ConflictScope
                or VacationOpeningLoteDecisionKind.ConflictContent)
            {
                throw new InvalidOperationException(
                    $"Corrida {request.OpeningRunId}: {decision.Reason} " +
                    $"Existente(alcance='{lote.Alcance}', huella='{lote.Huella}').");
            }

            if (!existingByEmployee.TryAdd(lote.EmployeeId, lote))
            {
                throw new InvalidOperationException(
                    $"Corrida {request.OpeningRunId}: el empleado {lote.EmployeeId} tiene más de un lote " +
                    "en la misma corrida; la identidad de corrida es inconsistente.");
            }
        }

        var lotes = new Dictionary<int, LoteState>();
        var movimientos = 0;
        var ledgerRows = 0;
        var assignments = 0;
        var conventions = 0;

        foreach (var employeeGroup in request.Items.GroupBy(item => item.EmployeeId))
        {
            var employeeId = employeeGroup.Key;
            if (existingByEmployee.TryGetValue(employeeId, out var existing))
            {
                lotes[employeeId] = new LoteState(
                    existing.LoteId,
                    !string.Equals(existing.Estado, "Abierto", StringComparison.OrdinalIgnoreCase));
            }
            else if (sameRun)
            {
                throw new InvalidOperationException(
                    $"Corrida {request.OpeningRunId}: existe la corrida pero no hay lote para el empleado " +
                    $"{employeeId}. No se recrean lotes de una corrida ya identificada.");
            }
            else
            {
                var loteId = await CreateLoteAsync(
                    connection, transaction, employeeId, request, scope, contentHash, cancellationToken);
                lotes[employeeId] = new LoteState(loteId, Closed: false);
            }

            var lote = lotes[employeeId];
            foreach (var item in employeeGroup)
            {
                if (item.IsSuspense)
                {
                    if (item.Suspense != 0m
                        && await EnsureMovementAsync(connection, transaction, lote.LoteId, lote.Closed, item,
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

                    if (await EnsureMovementAsync(connection, transaction, lote.LoteId, lote.Closed, item,
                            component.Component, component.Type, component.Bag, component.Period,
                            component.Days, request, cancellationToken))
                    {
                        movimientos++;
                    }
                }

                if (await EnsureLedgerAsync(
                        connection, transaction, lote.LoteId, lote.Closed, item, request, cancellationToken))
                {
                    ledgerRows++;
                }
            }
        }

        foreach (var assignment in request.Assignments ?? [])
        {
            if (!lotes.TryGetValue(assignment.EmployeeId, out var lote))
                throw new InvalidOperationException(
                    $"La asignación de la solicitud {assignment.VacationId} no tiene lote para el empleado {assignment.EmployeeId}.");

            var movementId = await FindGoceMovementAsync(connection, transaction, lote.LoteId,
                assignment.EmployeeId, assignment.Period, cancellationToken);
            if (movementId is null)
                throw new InvalidOperationException(
                    $"La asignación de la solicitud {assignment.VacationId} no encuentra movimiento Goce " +
                    $"para el empleado {assignment.EmployeeId}, período {assignment.Period}.");

            if (await EnsureAssignmentAsync(connection, transaction, lote.LoteId, lote.Closed, movementId.Value,
                    assignment, cancellationToken))
            {
                assignments++;
            }
        }

        foreach (var convention in request.Conventions ?? [])
        {
            if (!lotes.TryGetValue(convention.EmployeeId, out var lote)) continue;
            if (await EnsureConventionAsync(connection, transaction, lote.LoteId, lote.Closed,
                    convention, cancellationToken))
            {
                conventions++;
            }
        }

        return new VacationOpeningStagingResult(
            lotes.Count, movimientos, ledgerRows, assignments, conventions, Committed: true);
    }

    private static async Task AcquireRunLockAsync(
        DbConnection connection,
        DbTransaction transaction,
        int openingRunId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "DECLARE @resultado INT; " +
            "EXEC @resultado = sp_getapplock " +
            " @Resource = @recurso, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000; " +
            "SELECT @resultado;";
        Add(command, "@recurso", $"VacationOpeningRun:{openingRunId}");
        var result = await command.ExecuteScalarAsync(cancellationToken);
        if (result is null || result == DBNull.Value || Convert.ToInt32(result) < 0)
        {
            throw new InvalidOperationException(
                $"No se pudo adquirir el bloqueo exclusivo de la corrida {openingRunId}. " +
                "Otra ejecución podría estar validando la misma identidad.");
        }
    }

    private static async Task<IReadOnlyList<ExistingLote>> LoadRunLotesAsync(
        DbConnection connection,
        DbTransaction transaction,
        int openingRunId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT LoteID, EmployeeID, Estado, Alcance, Huella FROM Remapeo_Lotes WITH (UPDLOCK, HOLDLOCK) " +
            "WHERE Alcance = @alcanceExacto OR Alcance LIKE @alcancePrefijo;";
        Add(command, "@alcanceExacto", $"OpeningRun:{openingRunId}");
        Add(command, "@alcancePrefijo", $"OpeningRun:{openingRunId}|%");

        var result = new List<ExistingLote>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new ExistingLote(
                reader.GetInt32(0),
                reader.GetInt32(1),
                ReadNullableString(reader, 2),
                ReadNullableString(reader, 3),
                ReadNullableString(reader, 4)));
        }

        return result;
    }

    private static async Task<int> CreateLoteAsync(
        DbConnection connection,
        DbTransaction transaction,
        int employeeId,
        VacationOpeningStagingRequest request,
        string scope,
        string contentHash,
        CancellationToken cancellationToken)
    {
        if (request.SupersedeOpeningRunId is { } supersededRunId)
        {
            await using var supersede = connection.CreateCommand();
            supersede.Transaction = transaction;
            supersede.CommandText =
                "UPDATE Remapeo_Lotes SET Estado = 'Descartado', CerradoEl = SYSUTCDATETIME() " +
                "WHERE EmployeeID = @employee AND Estado = 'Abierto' " +
                "AND (Alcance = @exact OR Alcance LIKE @prefix);";
            Add(supersede, "@employee", employeeId);
            Add(supersede, "@exact", $"OpeningRun:{supersededRunId}");
            Add(supersede, "@prefix", $"OpeningRun:{supersededRunId}|%");
            await supersede.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var openLote = connection.CreateCommand())
        {
            openLote.Transaction = transaction;
            openLote.CommandText =
                "SELECT TOP 1 Alcance FROM Remapeo_Lotes WITH (UPDLOCK, HOLDLOCK) " +
                "WHERE EmployeeID = @employee AND Estado = 'Abierto';";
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

    private static async Task<bool> EnsureMovementAsync(
        DbConnection connection,
        DbTransaction transaction,
        int loteId,
        bool loteClosed,
        VacationOpeningCandidateResult item,
        string component,
        string type,
        string bag,
        string? period,
        decimal days,
        VacationOpeningStagingRequest request,
        CancellationToken cancellationToken)
    {
        var postingKey = $"{item.PostingKey}:{component}";
        var sourceRecordKey = $"Opening:{component}";
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText =
                "SELECT TempMovimientoID, LoteID, EmployeeID, TipoMovimiento, Bolsa, Periodo, Dias, " +
                " VinculoLaboralId, EarningPeriodId, OpeningRunId, SourceHash, SourceRecordKey " +
                "FROM Vacaciones_Movimientos_Temp WHERE PostingKey = @posting;";
            Add(select, "@posting", postingKey);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var existing = new
                {
                    LoteId = reader.GetInt32(1),
                    EmployeeId = reader.GetInt32(2),
                    TipoMovimiento = reader.GetString(3),
                    Bolsa = ReadNullableString(reader, 4),
                    Periodo = ReadNullableString(reader, 5),
                    Dias = reader.GetDecimal(6),
                    VinculoLaboralId = ReadNullableString(reader, 7),
                    EarningPeriodId = ReadNullableString(reader, 8),
                    OpeningRunId = reader.IsDBNull(9) ? (int?)null : reader.GetInt32(9),
                    SourceHash = ReadNullableString(reader, 10),
                    SourceRecordKey = ReadNullableString(reader, 11),
                };

                if (existing.LoteId != loteId
                    || existing.EmployeeId != item.EmployeeId
                    || !string.Equals(existing.TipoMovimiento, type, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(existing.Bolsa, bag, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(existing.Periodo, period, StringComparison.OrdinalIgnoreCase)
                    || existing.Dias != days
                    || !string.Equals(existing.VinculoLaboralId, item.VinculoLaboralId, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(existing.EarningPeriodId, period, StringComparison.OrdinalIgnoreCase)
                    || existing.OpeningRunId != request.OpeningRunId
                    || !string.Equals(existing.SourceHash, item.SourceHash, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(existing.SourceRecordKey, sourceRecordKey, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Conflicto de PostingKey '{postingKey}': ya existe un movimiento con contenido distinto. " +
                        "No se omite silenciosamente.");
                }

                return false;
            }
        }

        if (loteClosed)
        {
            throw new InvalidOperationException(
                $"El lote {loteId} está cerrado o descartado y falta el movimiento '{postingKey}'. " +
                "No se escribe en un lote cerrado.");
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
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
        Add(command, "@posting", postingKey);
        Add(command, "@component", sourceRecordKey);
        Add(command, "@hash", item.SourceHash);
        Add(command, "@run", request.OpeningRunId);
        Add(command, "@confidence", item.Confidence);
        Add(command, "@review", item.RequiresReview ? "Revision" : "Aprobado");
        await command.ExecuteNonQueryAsync(cancellationToken);
        return true;
    }

    private static async Task<bool> EnsureLedgerAsync(
        DbConnection connection,
        DbTransaction transaction,
        int loteId,
        bool loteClosed,
        VacationOpeningCandidateResult item,
        VacationOpeningStagingRequest request,
        CancellationToken cancellationToken)
    {
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText =
                "SELECT TempLedgerID, Ganadas, Tomadas, Compensadas, Truncas, SaldoPendiente, " +
                " VinculoLaboralId, EarningPeriodId, OpeningRunId, SourceHash, ReservasAprobadas, Suspense, " +
                " Tipo, Acumuladas " +
                "FROM Vacaciones_LedgerFinal_Temp " +
                "WHERE LoteID = @lote AND EmployeeID = @employee AND Periodo = @period AND Tipo = @type;";
            Add(select, "@lote", loteId);
            Add(select, "@employee", item.EmployeeId);
            Add(select, "@period", item.Period);
            Add(select, "@type", item.LedgerType);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var existing = new
                {
                    Ganadas = reader.GetDecimal(1),
                    Tomadas = reader.GetDecimal(2),
                    Compensadas = reader.GetDecimal(3),
                    Truncas = reader.GetDecimal(4),
                    SaldoPendiente = reader.GetDecimal(5),
                    VinculoLaboralId = ReadNullableString(reader, 6),
                    EarningPeriodId = ReadNullableString(reader, 7),
                    OpeningRunId = reader.IsDBNull(8) ? (int?)null : reader.GetInt32(8),
                    SourceHash = ReadNullableString(reader, 9),
                    ReservasAprobadas = reader.GetDecimal(10),
                    Suspense = reader.GetDecimal(11),
                    LedgerType = ReadNullableString(reader, 12),
                    Acumuladas = reader.GetDecimal(13),
                };

                if (existing.Ganadas != item.DerechosGenerados
                    || existing.Tomadas != item.GoceEfectivo
                    || existing.Compensadas != item.Compensaciones
                    || existing.Truncas != item.TruncasGeneradas
                    || existing.SaldoPendiente != item.Neto
                    || !string.Equals(existing.VinculoLaboralId, item.VinculoLaboralId, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(existing.EarningPeriodId, item.Period, StringComparison.OrdinalIgnoreCase)
                    || existing.OpeningRunId != request.OpeningRunId
                    || !string.Equals(existing.SourceHash, item.SourceHash, StringComparison.OrdinalIgnoreCase)
                    || existing.ReservasAprobadas != item.ReservasAprobadas
                    || existing.Suspense != item.Suspense
                    || !string.Equals(existing.LedgerType, item.LedgerType, StringComparison.OrdinalIgnoreCase)
                    || existing.Acumuladas != item.Acumuladas)
                {
                    throw new InvalidOperationException(
                        $"Conflicto de Ledger Temp para empleado {item.EmployeeId}, período {item.Period}: " +
                        "ya existe una fila con contenido distinto. No se omite silenciosamente.");
                }

                return false;
            }
        }

        if (loteClosed)
        {
            throw new InvalidOperationException(
                $"El lote {loteId} está cerrado o descartado y falta el Ledger del período {item.Period}.");
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO Vacaciones_LedgerFinal_Temp " +
            "(LoteID, EmployeeID, Periodo, InicioPeriodo, FinPeriodo, MaximoGoce, Tipo, Ganadas, Tomadas, " +
            " Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas, SaldoPendiente, EstadoTemp, CalculadoEl, " +
            " VinculoLaboralId, EarningPeriodId, OpeningRunId, SourceHash, Confianza, ReservasAprobadas, Suspense) " +
            "VALUES (@lote, @employee, @period, NULL, NULL, NULL, @type, @ganadas, @tomadas, @compensadas, " +
            " 0, 0, @truncas, @acumuladas, @saldo, 'Borrador', SYSUTCDATETIME(), @vinculo, @earning, @run, @hash, @confidence, " +
            " @reservas, @suspense);";
        Add(command, "@lote", loteId);
        Add(command, "@employee", item.EmployeeId);
        Add(command, "@period", item.Period);
        Add(command, "@type", item.LedgerType);
        Add(command, "@acumuladas", item.Acumuladas);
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
        return true;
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

    private static async Task<bool> EnsureAssignmentAsync(
        DbConnection connection,
        DbTransaction transaction,
        int loteId,
        bool loteClosed,
        int movementId,
        VacationOpeningStageAssignment assignment,
        CancellationToken cancellationToken)
    {
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText =
                "SELECT TempAsignacionID, Dias, VinculoLaboralId, EarningPeriodId FROM Solicitud_Asignaciones_Temp " +
                "WHERE LoteID = @lote AND VacationID = @vacation AND TempMovimientoID = @movement " +
                "AND Bolsa = @bag AND Periodo = @period;";
            Add(select, "@lote", loteId);
            Add(select, "@vacation", assignment.VacationId);
            Add(select, "@movement", movementId);
            Add(select, "@bag", assignment.Bag);
            Add(select, "@period", assignment.Period);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var existingDays = reader.GetDecimal(1);
                var existingVinculo = ReadNullableString(reader, 2);
                var existingEarning = ReadNullableString(reader, 3);
                if (existingDays != assignment.Days
                    || !string.Equals(existingVinculo, assignment.VinculoLaboralId, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(existingEarning, assignment.Period, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Conflicto de asignación Temp para solicitud {assignment.VacationId}, " +
                        $"período {assignment.Period}: contenido distinto.");
                }

                return false;
            }
        }

        if (loteClosed)
        {
            throw new InvalidOperationException(
                $"El lote {loteId} está cerrado o descartado y falta la asignación de la solicitud " +
                $"{assignment.VacationId} para el período {assignment.Period}.");
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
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
        return true;
    }

    private static async Task<bool> EnsureConventionAsync(
        DbConnection connection,
        DbTransaction transaction,
        int loteId,
        bool loteClosed,
        VacationOpeningStageConvention convention,
        CancellationToken cancellationToken)
    {
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText =
                "SELECT TempConvenioID, DiasAcumulados, FechaDocumento, NumeroDocumentoLegal, VinculoLaboralId " +
                "FROM Convenios_Acumulacion_Temp " +
                "WHERE LoteID = @lote AND EmployeeID = @employee AND PeriodoAcumulado = @period;";
            Add(select, "@lote", loteId);
            Add(select, "@employee", convention.EmployeeId);
            Add(select, "@period", convention.Period);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var existingDays = reader.GetDecimal(1);
                var existingDate = reader.GetDateTime(2);
                var existingDocument = ReadNullableString(reader, 3);
                var existingVinculo = ReadNullableString(reader, 4);
                if (existingDays != convention.Days
                    || DateOnly.FromDateTime(existingDate) != convention.DocumentDate
                    || !string.Equals(existingDocument, convention.DocumentNumber, StringComparison.Ordinal)
                    || !string.Equals(existingVinculo, convention.VinculoLaboralId, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Conflicto de convenio Temp para empleado {convention.EmployeeId}, " +
                        $"período {convention.Period}: contenido distinto.");
                }

                return false;
            }
        }

        if (loteClosed)
        {
            throw new InvalidOperationException(
                $"El lote {loteId} está cerrado o descartado y falta el convenio del período {convention.Period}.");
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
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
        return true;
    }

    private static string? ReadNullableString(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private sealed record ExistingLote(
        int LoteId,
        int EmployeeId,
        string? Estado,
        string? Alcance,
        string? Huella);

    private sealed record LoteState(int LoteId, bool Closed);
}
