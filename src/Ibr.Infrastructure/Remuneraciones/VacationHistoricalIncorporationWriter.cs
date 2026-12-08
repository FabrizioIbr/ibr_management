using System.Data;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ibr.Infrastructure.Remuneraciones;

/// <summary>
/// Escritura transaccional de la evidencia histórica. No llama a los servicios de acuerdos,
/// no crea movimientos y no reproyecta el Ledger. La idempotencia se garantiza por
/// <see cref="AcuerdoCompra.SourceRecordKey"/> / <see cref="ConvenioAcumulacion.SourceRecordKey"/>.
/// </summary>
public static class VacationHistoricalIncorporationWriter
{
    private const decimal Tolerance = 0.01m;

    public static async Task<ConciliacionHistoricaIncorporacionResultDto> WriteAsync(
        IbrDbContext db,
        IReadOnlyList<ConciliacionHistoricaRegistroDto> candidates,
        string actor,
        string? reason,
        DateTime createdAtUtc,
        CancellationToken cancellationToken = default)
    {
        var items = new List<ConciliacionHistoricaIncorporacionItemDto>();
        var errors = new List<string>();

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            IDbContextTransaction? transaction = null;
            try
            {
                transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
                await AcquirePurchaseLocksAsync(db, candidates, cancellationToken);

                var purchases = candidates
                    .Where(record => record.Tipo == ConciliacionHistoricaTipo.Compra)
                    .ToList();
                var conventions = candidates
                    .Where(record => record.Tipo == ConciliacionHistoricaTipo.Acumulacion)
                    .ToList();

                var existingPurchaseKeys = await db.AcuerdosCompra.AsNoTracking()
                    .Where(row => row.SourceRecordKey != null)
                    .Select(row => row.SourceRecordKey!)
                    .ToListAsync(cancellationToken);
                var existingConventionKeys = await db.ConveniosAcumulacion.AsNoTracking()
                    .Where(row => row.SourceRecordKey != null)
                    .Select(row => row.SourceRecordKey!)
                    .ToListAsync(cancellationToken);
                var purchaseKeys = existingPurchaseKeys.ToHashSet(StringComparer.Ordinal);
                var conventionKeys = existingConventionKeys.ToHashSet(StringComparer.Ordinal);

                var employeeIds = candidates.Select(record => record.EmployeeId ?? 0)
                    .Where(id => id > 0).Distinct().ToArray();
                var employees = await db.Employees.AsNoTracking()
                    .Where(employee => employeeIds.Contains(employee.EmployeeId))
                    .Select(employee => new EmployeeIdentity(employee.EmployeeId, employee.HireDate, employee.FechaCese))
                    .ToListAsync(cancellationToken);
                var employeeMap = employees.ToDictionary(employee => employee.EmployeeId);
                var periods = await db.EmployeePeriods.AsNoTracking()
                    .Where(period => employeeIds.Contains(period.EmployeeId))
                    .ToListAsync(cancellationToken);
                var periodsByEmployee = periods.GroupBy(period => period.EmployeeId)
                    .ToDictionary(group => group.Key, group => group.ToList());

                var ledger = await db.LedgerFinales.AsNoTracking()
                    .Where(row => row.IsCurrent && employeeIds.Contains(row.EmployeeId))
                    .Select(row => new
                    {
                        row.EmployeeId,
                        row.Period,
                        row.VinculoLaboralId,
                        row.CompensatedDays
                    })
                    .ToListAsync(cancellationToken);
                var ledgerCompensated = ledger
                    .GroupBy(row => (
                        row.EmployeeId,
                        Vinculo: (row.VinculoLaboralId ?? string.Empty).Trim(),
                        Period: NormalizePeriod(row.Period)))
                    .ToDictionary(group => group.Key, group => group.Sum(row => Math.Abs(row.CompensatedDays)));

                var existingAgreements = await db.AcuerdosCompra.AsNoTracking()
                    .Where(row => employeeIds.Contains(row.EmployeeId)
                                  && row.Estado != "Anulado"
                                  && (row.EsHistorico || row.DocumentoFirmado))
                    .Select(row => new { row.EmployeeId, row.PeriodoComprado, row.VinculoLaboralId, row.DiasComprados })
                    .ToListAsync(cancellationToken);
                var consumedByGroup = existingAgreements
                    .GroupBy(row => (
                        row.EmployeeId,
                        Vinculo: (row.VinculoLaboralId ?? string.Empty).Trim(),
                        Period: NormalizePeriod(row.PeriodoComprado)))
                    .ToDictionary(group => group.Key, group => group.Sum(row => row.DiasComprados));

                var movementIds = candidates
                    .Where(record => record.MovimientoContableId is > 0)
                    .Select(record => record.MovimientoContableId!.Value)
                    .Distinct()
                    .ToArray();
                var validMovements = await db.VacationMovements.AsNoTracking()
                    .Where(movement => movementIds.Contains(movement.Id))
                    .Select(movement => new MovementIdentity(movement.Id, movement.EmployeeId))
                    .ToListAsync(cancellationToken);
                var movementMap = validMovements.ToDictionary(movement => movement.Id);

                foreach (var record in purchases)
                {
                    var validation = ValidateCandidate(record, employeeMap, periodsByEmployee);
                    if (validation is not null)
                    {
                        errors.Add(validation);
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(record.SourceRecordKey))
                    {
                        errors.Add($"{record.Id}: falta SourceRecordKey.");
                        continue;
                    }

                    if (purchaseKeys.Contains(record.SourceRecordKey))
                    {
                        items.Add(Item(record, "Omitido", "Ya incorporado por SourceRecordKey."));
                        continue;
                    }

                    if (record.DiasReconocidosLedger + Tolerance < record.Dias)
                    {
                        errors.Add($"{record.Id}: el Ledger reconoce {record.DiasReconocidosLedger:0.##} días y el registro tiene {record.Dias:0.##}.");
                    }
                }

                foreach (var record in conventions)
                {
                    var validation = ValidateCandidate(record, employeeMap, periodsByEmployee);
                    if (validation is not null)
                    {
                        errors.Add(validation);
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(record.SourceRecordKey))
                    {
                        errors.Add($"{record.Id}: falta SourceRecordKey.");
                        continue;
                    }

                    if (conventionKeys.Contains(record.SourceRecordKey))
                    {
                        items.Add(Item(record, "Omitido", "Ya incorporado por SourceRecordKey."));
                        continue;
                    }
                }

                if (errors.Count > 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Failure("Validación rechazada. No se escribió ningún registro.", errors, items);
                }

                // Ningún reconocimiento contable se reutiliza: la suma de compras por vínculo y
                // período no puede exceder el Ledger disponible menos lo ya reclamado.
                var purchasesToInsert = purchases
                    .Where(record => record.SourceRecordKey is not null && !purchaseKeys.Contains(record.SourceRecordKey))
                    .ToList();
                var conventionsToInsert = conventions
                    .Where(record => record.SourceRecordKey is not null && !conventionKeys.Contains(record.SourceRecordKey))
                    .ToList();

                foreach (var group in purchasesToInsert
                             .GroupBy(record => (
                                 EmployeeId: record.EmployeeId!.Value,
                                 Vinculo: (record.VinculoLaboralId ?? string.Empty).Trim(),
                                 Period: NormalizePeriod(record.Periodo)))
                             .Where(group => group.Any()))
                {
                    var requested = group.Sum(record => record.Dias);
                    var available = ledgerCompensated.GetValueOrDefault(group.Key)
                                    - consumedByGroup.GetValueOrDefault(group.Key);
                    if (requested > available + Tolerance)
                    {
                        errors.Add(
                            $"Empleado {group.Key.EmployeeId}, período {group.Key.Period}, vínculo {group.Key.Vinculo}: " +
                            $"las compras suman {requested:0.##} días y el reconocimiento disponible es {available:0.##}. " +
                            "No se reutiliza el mismo reconocimiento contable.");
                    }
                }

                if (errors.Count > 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Failure("Validación de reconocimiento rechazada. No se escribió ningún registro.", errors, items);
                }

                foreach (var record in purchasesToInsert)
                {
                    var movementId = ValidateMovement(record, movementMap);
                    if (movementId is null && record.MovimientoContableId is > 0)
                    {
                        errors.Add($"{record.Id}: el movimiento #{record.MovimientoContableId} no existe o pertenece a otro empleado.");
                        continue;
                    }

                    db.AcuerdosCompra.Add(new AcuerdoCompra
                    {
                        EmployeeId = record.EmployeeId!.Value,
                        MovementId = movementId,
                        NumeroDocumentoLegal = null,
                        PeriodoComprado = record.Periodo!.Trim(),
                        DiasComprados = record.Dias,
                        MontoPagado = null,
                        FechaDocumento = null,
                        DocumentoSubidoBuk = false,
                        DocumentoFirmado = false,
                        Estado = "Aprobado",
                        EsHistorico = true,
                        EstadoContable = EstadoContableHistorico.YaContabilizado,
                        SourceRecordKey = record.SourceRecordKey,
                        VinculoLaboralId = record.VinculoLaboralId,
                        EarningPeriodId = record.Periodo,
                        CreatedAt = createdAtUtc
                    });
                    db.HistoricalIncorporationAudits.Add(Audit(record, HistoricalIncorporationAction.Incorporar, actor, createdAtUtc, reason));
                    items.Add(Item(record, "Insertado", "Compra histórica ya contabilizada; no genera movimiento."));
                }

                foreach (var record in conventionsToInsert)
                {
                    var movementId = ValidateMovement(record, movementMap);
                    if (movementId is null && record.MovimientoContableId is > 0)
                    {
                        errors.Add($"{record.Id}: el movimiento #{record.MovimientoContableId} no existe o pertenece a otro empleado.");
                        continue;
                    }

                    db.ConveniosAcumulacion.Add(new ConvenioAcumulacion
                    {
                        EmployeeId = record.EmployeeId!.Value,
                        MovementId = movementId,
                        NumeroDocumentoLegal = null,
                        PeriodoAcumulado = record.Periodo!.Trim(),
                        DiasAcumulados = record.Dias,
                        FechaDocumento = null,
                        DocumentoSubidoBuk = false,
                        DocumentoFirmado = false,
                        Estado = "Activo",
                        EsHistorico = true,
                        EstadoContable = EstadoContableHistorico.SinImpacto,
                        SourceRecordKey = record.SourceRecordKey,
                        VinculoLaboralId = record.VinculoLaboralId,
                        EarningPeriodId = record.Periodo,
                        CreatedAt = createdAtUtc
                    });
                    db.HistoricalIncorporationAudits.Add(Audit(record, HistoricalIncorporationAction.Incorporar, actor, createdAtUtc, reason));
                    items.Add(Item(record, "Insertado", "Acumulación histórica incorporada sin protección automática."));
                }

                if (errors.Count > 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Failure("Movimientos inválidos. No se escribió ningún registro.", errors, items);
                }

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                var purchaseItems = items.Where(item => item.Tipo == ConciliacionHistoricaTipo.Compra && item.Resultado == "Insertado").ToList();
                var conventionItems = items.Where(item => item.Tipo == ConciliacionHistoricaTipo.Acumulacion && item.Resultado == "Insertado").ToList();
                return new ConciliacionHistoricaIncorporacionResultDto(
                    true,
                    "Incorporado",
                    $"Incorporación histórica completada: {purchaseItems.Count} compras y {conventionItems.Count} acumulaciones. Sin movimientos nuevos.",
                    purchaseItems.Count,
                    purchaseItems.Sum(item => item.Dias),
                    conventionItems.Count,
                    conventionItems.Sum(item => item.Dias),
                    items.Count(item => item.Resultado == "Omitido"),
                    items,
                    errors);
            }
            catch (Exception exception)
            {
                if (transaction is not null)
                    await transaction.RollbackAsync(cancellationToken);
                return Failure(
                    "La incorporación falló y fue revertida por completo.",
                    [exception.ToString()],
                    items);
            }
            finally
            {
                if (transaction is not null)
                    await transaction.DisposeAsync();
            }
        });
    }

    public static async Task<ConciliacionHistoricaIncorporacionResultDto> DocumentAsync(
        IbrDbContext db,
        ConciliacionHistoricaDocumentoInput input,
        string actor,
        DateTime updatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                if (input.FechaDocumento == default)
                    return Failure("La fecha del documento es obligatoria para documentar.", ["FechaDocumento vacía."], []);
                if (string.IsNullOrWhiteSpace(actor))
                    return Failure("Falta el autorizador.", ["AutorizadoPor vacío."], []);

                if (input.Tipo == ConciliacionHistoricaTipo.Compra)
                {
                    var entity = await db.AcuerdosCompra.FirstOrDefaultAsync(row => row.Id == input.Id, cancellationToken);
                    if (entity is null || !entity.EsHistorico)
                        return Failure("No existe una compra histórica con ese identificador.", ["Registro no histórico o inexistente."], []);
                    entity.FechaDocumento = input.FechaDocumento;
                    entity.NumeroDocumentoLegal = string.IsNullOrWhiteSpace(input.NumeroDocumentoLegal)
                        ? null : input.NumeroDocumentoLegal.Trim();
                    entity.DocumentoFirmado = input.DocumentoFirmado;
                    entity.DocumentoSubidoBuk = input.DocumentoSubidoBuk;
                    entity.EstadoContable = EstadoContableHistorico.YaContabilizado;
                    db.HistoricalIncorporationAudits.Add(new HistoricalIncorporationAudit
                    {
                        Action = HistoricalIncorporationAction.Documentar,
                        Actor = actor,
                        Tipo = ConciliacionHistoricaTipo.Compra,
                        SourceRecordKey = entity.SourceRecordKey ?? $"Compra:{entity.Id}",
                        EmployeeId = entity.EmployeeId,
                        Period = entity.PeriodoComprado,
                        Days = entity.DiasComprados,
                        MovementId = entity.MovementId,
                        Detail = "Documentación de compra histórica; sin movimiento ni descuento adicional.",
                        Date = updatedAtUtc
                    });
                }
                else if (input.Tipo == ConciliacionHistoricaTipo.Acumulacion)
                {
                    var entity = await db.ConveniosAcumulacion.FirstOrDefaultAsync(row => row.Id == input.Id, cancellationToken);
                    if (entity is null || !entity.EsHistorico)
                        return Failure("No existe una acumulación histórica con ese identificador.", ["Registro no histórico o inexistente."], []);
                    entity.FechaDocumento = input.FechaDocumento;
                    entity.NumeroDocumentoLegal = string.IsNullOrWhiteSpace(input.NumeroDocumentoLegal)
                        ? null : input.NumeroDocumentoLegal.Trim();
                    entity.DocumentoFirmado = input.DocumentoFirmado;
                    entity.DocumentoSubidoBuk = input.DocumentoSubidoBuk;
                    entity.EstadoContable = EstadoContableHistorico.SinImpacto;
                    db.HistoricalIncorporationAudits.Add(new HistoricalIncorporationAudit
                    {
                        Action = HistoricalIncorporationAction.Documentar,
                        Actor = actor,
                        Tipo = ConciliacionHistoricaTipo.Acumulacion,
                        SourceRecordKey = entity.SourceRecordKey ?? $"Acumulacion:{entity.Id}",
                        EmployeeId = entity.EmployeeId,
                        Period = entity.PeriodoAcumulado,
                        Days = entity.DiasAcumulados,
                        MovementId = entity.MovementId,
                        Detail = "Documentación de acumulación histórica; no crea derechos ni movimiento.",
                        Date = updatedAtUtc
                    });
                }
                else
                {
                    return Failure("Tipo histórico no reconocido.", ["Usa Compra o Acumulacion."], []);
                }

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new ConciliacionHistoricaIncorporacionResultDto(
                    true, "Documentado", "Documentación actualizada sin impacto contable.",
                    0, 0m, 0, 0m, 0, [], []);
            }
            catch (Exception exception)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Failure("No se pudo actualizar la documentación; cambios revertidos.",
                    [exception.GetBaseException().Message], []);
            }
        });
    }

    /// <summary>
    /// Serializa las incorporaciones que compiten por el mismo reconocimiento contable. En SQL
    /// Server se usa sp_getapplock (propietario = transacción); en SQLite basta la transacción
    /// serializable y el bloqueo de escritura del motor.
    /// </summary>
    private static async Task AcquirePurchaseLocksAsync(
        IbrDbContext db,
        IReadOnlyList<ConciliacionHistoricaRegistroDto> candidates,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsSqlServer()) return;

        var groups = candidates
            .Where(record => record.Tipo == ConciliacionHistoricaTipo.Compra
                             && record.EmployeeId is > 0
                             && !string.IsNullOrWhiteSpace(record.VinculoLaboralId)
                             && !string.IsNullOrWhiteSpace(record.Periodo))
            .Select(record => (
                EmployeeId: record.EmployeeId!.Value,
                Vinculo: record.VinculoLaboralId!.Trim(),
                Period: NormalizePeriod(record.Periodo)))
            .Distinct()
            .OrderBy(group => group.EmployeeId)
            .ThenBy(group => group.Vinculo, StringComparer.Ordinal)
            .ThenBy(group => group.Period, StringComparer.Ordinal)
            .ToList();

        foreach (var group in groups)
        {
            var resource = $"Remuneraciones:Historico:{group.EmployeeId}:{group.Vinculo}:{group.Period}";
            var transaction = db.Database.CurrentTransaction
                ?? throw new InvalidOperationException(
                    "La incorporación histórica requiere una transacción activa para adquirir el bloqueo.");
            var connection = db.Database.GetDbConnection();

            await using var command = connection.CreateCommand();
            command.Transaction = transaction.GetDbTransaction();
            command.CommandTimeout = 120;
            command.CommandText =
                "DECLARE @resultado INT; " +
                "EXEC @resultado = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', " +
                "@LockOwner = 'Transaction', @LockTimeout = 15000; " +
                "SELECT @resultado;";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@recurso";
            parameter.Value = resource;
            command.Parameters.Add(parameter);

            var raw = await command.ExecuteScalarAsync(cancellationToken);
            if (raw is null or DBNull)
                throw new InvalidOperationException(
                    $"sp_getapplock no devolvió código para {group.EmployeeId}/{group.Period}.");

            var result = Convert.ToInt32(raw);
            if (result < 0)
                throw new InvalidOperationException(
                    $"No se pudo bloquear el reconocimiento histórico de {group.EmployeeId}/{group.Period} " +
                    $"(código {result}). Reintenta la operación.");
        }
    }

    private sealed record EmployeeIdentity(int EmployeeId, DateOnly? HireDate, DateOnly? FechaCese);
    private sealed record MovementIdentity(int Id, int EmployeeId);

    private static string? ValidateCandidate(
        ConciliacionHistoricaRegistroDto record,
        IReadOnlyDictionary<int, EmployeeIdentity> employees,
        IReadOnlyDictionary<int, List<EmployeePeriod>> periodsByEmployee)
    {
        if (record.EmployeeId is not > 0) return $"{record.Id}: sin EmployeeID resuelto.";
        if (string.IsNullOrWhiteSpace(record.Periodo)) return $"{record.Id}: sin período.";
        if (string.IsNullOrWhiteSpace(record.VinculoLaboralId)) return $"{record.Id}: sin vínculo laboral.";
        if (record.Dias <= 0) return $"{record.Id}: días inválidos.";
        if (record.ImpactoContable != 0m) return $"{record.Id}: impacto contable distinto de cero.";

        if (!employees.TryGetValue(record.EmployeeId.Value, out var employee))
            return $"{record.Id}: el colaborador no existe.";

        try
        {
            var links = VacationLaborLinkResolver.Resolve(
                record.EmployeeId.Value, employee.HireDate, employee.FechaCese,
                periodsByEmployee.GetValueOrDefault(record.EmployeeId.Value));
            if (!links.Any(link => string.Equals(link.VinculoLaboralId, record.VinculoLaboralId,
                    StringComparison.OrdinalIgnoreCase)))
                return $"{record.Id}: el vínculo {record.VinculoLaboralId} no pertenece al colaborador.";
            if (links.Count > 1 && record.FechaInicio is { } start
                && links.Count(link => link.Contains(start)) != 1)
                return $"{record.Id}: vínculo laboral ambiguo para la fecha de inicio.";
        }
        catch (InvalidOperationException exception)
        {
            return $"{record.Id}: identidad laboral ambigua ({exception.Message}).";
        }

        return null;
    }

    private static int? ValidateMovement(
        ConciliacionHistoricaRegistroDto record,
        IReadOnlyDictionary<int, MovementIdentity> movementMap)
    {
        if (record.MovimientoContableId is not > 0) return null;
        if (!movementMap.TryGetValue(record.MovimientoContableId.Value, out var movement)) return null;
        return movement.EmployeeId == record.EmployeeId ? record.MovimientoContableId : null;
    }

    private static ConciliacionHistoricaIncorporacionItemDto Item(
        ConciliacionHistoricaRegistroDto record,
        string result,
        string detail) =>
        new(record.SourceRecordKey ?? record.Id, record.Tipo, record.EmployeeId, record.Periodo,
            record.Dias, record.Clasificacion, result, detail);

    private static HistoricalIncorporationAudit Audit(
        ConciliacionHistoricaRegistroDto record,
        string action,
        string actor,
        DateTime date,
        string? reason) =>
        new()
        {
            Action = action,
            Actor = actor,
            Tipo = record.Tipo,
            SourceRecordKey = record.SourceRecordKey ?? record.Id,
            EmployeeId = record.EmployeeId ?? 0,
            Period = record.Periodo ?? string.Empty,
            Days = record.Dias,
            MovementId = record.MovimientoContableId,
            Detail = reason ?? $"Archivo {record.Archivo}, hoja {record.Hoja}, fila {record.Fila}.",
            Date = date
        };

    private static ConciliacionHistoricaIncorporacionResultDto Failure(
        string message,
        IReadOnlyList<string> errors,
        IReadOnlyList<ConciliacionHistoricaIncorporacionItemDto> items) =>
        new(false, "Rechazado", message, 0, 0m, 0, 0m, 0, items, errors);

    private static string NormalizePeriod(string? period) =>
        (period ?? string.Empty).Replace('–', '-').Replace('—', '-').Replace(" ", string.Empty).Trim();
}



