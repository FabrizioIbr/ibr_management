using Ibr.Application.Auth;
using Ibr.Application.Maestros;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Remuneraciones;

/// <summary>
/// CRUD de convenios de acumulación y acuerdos de compra. Las fechas de documento son de calendario
/// (Lima); <c>CreatedAt</c> es una marca de auditoría en UTC. Cada alta, edición o baja sobrescribe
/// el Historial Corregido (C4) del periodo en la misma transacción.
/// </summary>
public sealed class RemuneracionesService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IImpersonationWriteGuard writeGuard,
    TimeProvider clock,
    IVacationHistoricalConciliationService? historicalConciliation = null,
    VacationFractionationService? vacationFractionation = null) : IRemuneracionesService
{
    private const decimal MaxDias = 999.99m;
    private const decimal MaxMonto = 99_999_999.99m;
    private const decimal MaxDiasCompra = 15m;

    private const string TipoReferenciaConvenio = "Convenio";
    private const string TipoReferenciaCompra = "Compra";

    public Task<IReadOnlyList<ConvenioAcumulacionDto>> GetConveniosAsync(CancellationToken cancellationToken = default) =>
        GetConveniosInternalAsync(null, cancellationToken);

    public Task<IReadOnlyList<ConvenioAcumulacionDto>> GetConveniosAsync(int employeeId, CancellationToken cancellationToken = default) =>
        GetConveniosInternalAsync(employeeId, cancellationToken);

    private async Task<IReadOnlyList<ConvenioAcumulacionDto>> GetConveniosInternalAsync(
        int? employeeId,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.ConveniosAcumulacion.AsNoTracking();
        if (employeeId is { } id) query = query.Where(convenio => convenio.EmployeeId == id);

        return await query
            .OrderByDescending(convenio => convenio.FechaDocumento)
            .ThenBy(convenio => convenio.Employee.FullName)
            .Select(convenio => new ConvenioAcumulacionDto(
                convenio.Id,
                convenio.EmployeeId,
                convenio.Employee.DocumentNumber,
                convenio.Employee.FullName,
                convenio.PeriodoAcumulado,
                convenio.DiasAcumulados,
                convenio.FechaDocumento,
                convenio.DocumentoSubidoBuk,
                convenio.DocumentoFirmado,
                convenio.Estado))
            .ToListAsync(cancellationToken);
    }

    public Task<IReadOnlyList<AcuerdoCompraDto>> GetAcuerdosAsync(CancellationToken cancellationToken = default) =>
        GetAcuerdosInternalAsync(null, cancellationToken);

    public Task<IReadOnlyList<AcuerdoCompraDto>> GetAcuerdosAsync(int employeeId, CancellationToken cancellationToken = default) =>
        GetAcuerdosInternalAsync(employeeId, cancellationToken);

    private async Task<IReadOnlyList<AcuerdoCompraDto>> GetAcuerdosInternalAsync(
        int? employeeId,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.AcuerdosCompra.AsNoTracking();
        if (employeeId is { } id) query = query.Where(acuerdo => acuerdo.EmployeeId == id);

        return await query
            .OrderByDescending(acuerdo => acuerdo.FechaDocumento)
            .ThenBy(acuerdo => acuerdo.Employee.FullName)
            .Select(acuerdo => new AcuerdoCompraDto(
                acuerdo.Id,
                acuerdo.EmployeeId,
                acuerdo.Employee.DocumentNumber,
                acuerdo.Employee.FullName,
                acuerdo.PeriodoComprado,
                acuerdo.DiasComprados,
                acuerdo.MontoPagado,
                acuerdo.FechaDocumento,
                acuerdo.DocumentoSubidoBuk,
                acuerdo.DocumentoFirmado,
                acuerdo.Estado))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<EmpleadoDocumentoDto>> SearchEmployeesAsync(string term, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Employees.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(term))
        {
            var terms = term.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            query = terms.Aggregate(query, (current, part) =>
                current.Where(employee =>
                    EF.Functions.Like(employee.FullName, $"%{part}%") ||
                    (employee.DocumentNumber != null && EF.Functions.Like(employee.DocumentNumber, $"%{part}%"))));
        }

        return await query
            .OrderBy(employee => employee.FullName)
            .Take(25)
            .Select(employee => new EmpleadoDocumentoDto(employee.EmployeeId, employee.FullName, employee.DocumentNumber))
            .ToListAsync(cancellationToken);
    }

    public async Task<SaveResult> SaveConvenioAsync(ConvenioAcumulacionInput input, CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var error = await ValidateAsync(
            db,
            input.EmployeeId, input.PeriodoAcumulado, input.DiasAcumulados, input.FechaDocumento,
            input.Estado, EstadosRemuneracion.Convenio, cancellationToken);
        if (error is not null) return SaveResult.Fail(error);

        var key = input.PeriodoAcumulado.Trim();
        var existingDays = await db.ConveniosAcumulacion.AsNoTracking()
            .Where(item => item.EmployeeId == input.EmployeeId
                           && item.PeriodoAcumulado == key
                           && item.Estado != "Anulado"
                           && (!input.Id.HasValue || item.Id != input.Id.Value))
            .Select(item => (decimal?)item.DiasAcumulados)
            .FirstOrDefaultAsync(cancellationToken);
        if (existingDays is { } dias)
        {
            return SaveResult.Fail(
                $"No es posible registrar otro convenio para {key}: ya existe uno con {dias:0.##} día(s). " +
                "Edita o elimina ese registro en Gestión Local antes de continuar.");
        }

        var convenioError = await ValidateConvenioAsync(db, input, key, cancellationToken);
        if (convenioError is not null) return SaveResult.Fail(convenioError);

        if (input.Id is null)
        {
            var accumulated = await db.LedgerFinales.AsNoTracking()
                .Where(row => row.EmployeeId == input.EmployeeId
                              && row.IsCurrent
                              && row.Period == key
                              && row.BagType == VacationLedgerCategory.LegalesVencidas)
                .Select(row => (decimal?)row.AccumulatedDays)
                .FirstOrDefaultAsync(cancellationToken);
            if (accumulated is > 0m)
            {
                return SaveResult.Fail(
                    $"No es posible crear un convenio para {key}: el Historial ya tiene {accumulated:0.##} día(s) en Acumuladas. " +
                    "Revisa o ajusta ese valor en el Panel de Control antes de continuar.");
            }
        }

        ConvenioAcumulacion convenio;
        var previousEmployeeId = 0;
        var previousPeriod = string.Empty;
        if (input.Id is { } id)
        {
            var existing = await db.ConveniosAcumulacion.FirstOrDefaultAsync(convenio => convenio.Id == id, cancellationToken);
            if (existing is null) return SaveResult.Fail("El convenio ya no existe. Actualiza el listado e int�ntalo de nuevo.");
            if (existing.EsHistorico)
                return SaveResult.Fail(
                    "Este convenio es histórico. Completa su documentación desde la incorporación histórica; " +
                    "no lo edites por la ruta de acuerdos nuevos porque podría generar movimientos.");
            convenio = existing;
            previousEmployeeId = convenio.EmployeeId;
            previousPeriod = convenio.PeriodoAcumulado;
        }
        else
        {
            convenio = new ConvenioAcumulacion { CreatedAt = clock.UtcStamp() };
            db.ConveniosAcumulacion.Add(convenio);
        }

        convenio.EmployeeId = input.EmployeeId;
        convenio.PeriodoAcumulado = input.PeriodoAcumulado.Trim();
        convenio.DiasAcumulados = input.DiasAcumulados;
        convenio.FechaDocumento = input.FechaDocumento;
        convenio.DocumentoSubidoBuk = input.DocumentoSubidoBuk;
        convenio.DocumentoFirmado = input.DocumentoFirmado;
        convenio.Estado = input.Estado.Trim();

        return await SaveWithLedgerAsync(
            db,
            async () =>
            {
                await SyncConvenioV2Async(db, convenio.EmployeeId, convenio.PeriodoAcumulado, cancellationToken);
                if (previousEmployeeId > 0 && !string.IsNullOrWhiteSpace(previousPeriod)
                    && (previousEmployeeId != convenio.EmployeeId
                        || !string.Equals(previousPeriod, convenio.PeriodoAcumulado, StringComparison.Ordinal)))
                {
                    await SyncConvenioV2Async(db, previousEmployeeId, previousPeriod, cancellationToken);
                }
            },
            "No se pudo guardar el convenio de acumulación.", cancellationToken);
    }

    public async Task<SaveResult> SaveAcuerdoAsync(AcuerdoCompraInput input, CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var error = await ValidateAsync(
            db,
            input.EmployeeId, input.PeriodoComprado, input.DiasComprados, input.FechaDocumento,
            input.Estado, EstadosRemuneracion.Compra, cancellationToken);
        if (error is not null) return SaveResult.Fail(error);

        if (input.MontoPagado is < 0)
        {
            return SaveResult.Fail("El monto pagado no puede ser negativo.");
        }

        if (input.MontoPagado > MaxMonto)
        {
            return SaveResult.Fail($"El monto pagado no puede superar {MaxMonto:N2}.");
        }

        var key = input.PeriodoComprado.Trim();

        // El tope es acumulativo por vínculo+período: varias compras se permiten mientras la suma,
        // incluidas las compensaciones históricas ya contabilizadas, no supere 15 días.
        var compraError = await ValidateCompraAsync(db, input, key, cancellationToken);
        if (compraError is not null) return SaveResult.Fail(compraError);

        AcuerdoCompra acuerdo;
        var previousEmployeeId = 0;
        var previousPeriod = string.Empty;
        if (input.Id is { } id)
        {
            var existing = await db.AcuerdosCompra.FirstOrDefaultAsync(acuerdo => acuerdo.Id == id, cancellationToken);
            if (existing is null) return SaveResult.Fail("El acuerdo de compra ya no existe. Actualiza el listado e int�ntalo de nuevo.");
            if (existing.EsHistorico)
                return SaveResult.Fail(
                    "Esta compra es histórica. Completa su documentación desde la incorporación histórica; " +
                    "no la edites por la ruta de acuerdos nuevos porque podría generar un descuento duplicado.");
            acuerdo = existing;
            previousEmployeeId = acuerdo.EmployeeId;
            previousPeriod = acuerdo.PeriodoComprado;
        }
        else
        {
            acuerdo = new AcuerdoCompra { CreatedAt = clock.UtcStamp() };
            db.AcuerdosCompra.Add(acuerdo);
        }

        acuerdo.EmployeeId = input.EmployeeId;
        acuerdo.PeriodoComprado = input.PeriodoComprado.Trim();
        acuerdo.DiasComprados = input.DiasComprados;
        acuerdo.MontoPagado = input.MontoPagado;
        acuerdo.FechaDocumento = input.FechaDocumento;
        acuerdo.DocumentoSubidoBuk = input.DocumentoSubidoBuk;
        acuerdo.DocumentoFirmado = input.DocumentoFirmado;
        acuerdo.Estado = input.Estado.Trim();

        return await SaveWithLedgerAsync(
            db,
            async () =>
            {
                await SyncCompraV2Async(db, acuerdo.EmployeeId, acuerdo.PeriodoComprado, cancellationToken);
                if (previousEmployeeId > 0 && !string.IsNullOrWhiteSpace(previousPeriod)
                    && (previousEmployeeId != acuerdo.EmployeeId
                        || !string.Equals(previousPeriod, acuerdo.PeriodoComprado, StringComparison.Ordinal)))
                {
                    await SyncCompraV2Async(db, previousEmployeeId, previousPeriod, cancellationToken);
                }
            },
            "No se pudo guardar el acuerdo de compra.", cancellationToken);
    }

    public async Task<SaveResult> DeleteConvenioAsync(int id, CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var convenio = await db.ConveniosAcumulacion.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (convenio is { EsHistorico: true })
            return SaveResult.Fail("Un convenio histórico no se elimina por la ruta de acuerdos nuevos; conserva la trazabilidad.");
        if (convenio is null) return SaveResult.Fail("El convenio ya no existe. Actualiza el listado e inténtalo de nuevo.");

        var employeeId = convenio.EmployeeId;
        var period = convenio.PeriodoAcumulado;
        db.ConveniosAcumulacion.Remove(convenio);

        return await SaveWithLedgerAsync(
            db,
            () => SyncConvenioV2Async(db, employeeId, period, cancellationToken),
            "No se pudo eliminar el convenio.", cancellationToken);
    }

    public async Task<SaveResult> DeleteAcuerdoAsync(int id, CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var acuerdo = await db.AcuerdosCompra.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (acuerdo is { EsHistorico: true })
            return SaveResult.Fail("Una compra histórica no se elimina por la ruta de acuerdos nuevos; conserva la trazabilidad.");
        if (acuerdo is null) return SaveResult.Fail("El acuerdo de compra ya no existe. Actualiza el listado e inténtalo de nuevo.");

        var employeeId = acuerdo.EmployeeId;
        var period = acuerdo.PeriodoComprado;
        db.AcuerdosCompra.Remove(acuerdo);

        return await SaveWithLedgerAsync(
            db,
            () => SyncCompraV2Async(db, employeeId, period, cancellationToken),
            "No se pudo eliminar el acuerdo de compra.", cancellationToken);
    }

    public async Task<RemuneracionSimulacionDto> SimularAcuerdoAsync(
        AcuerdoCompraInput input,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var key = input.PeriodoComprado?.Trim() ?? string.Empty;
        var warnings = new List<string>();

        var basic = await ValidateAsync(
            db, input.EmployeeId, input.PeriodoComprado, input.DiasComprados, input.FechaDocumento,
            input.Estado, EstadosRemuneracion.Compra, cancellationToken);
        var error = basic ?? await ValidateCompraAsync(db, input, key, cancellationToken);
        if (error is not null) warnings.Add(error);

        var rows = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == input.EmployeeId
                          && row.IsCurrent
                          && row.Period == key
                          && (row.BagType == VacationLedgerCategory.Legales
                              || row.BagType == VacationLedgerCategory.LegalesVencidas))
            .Select(row => new { row.BagType, row.PendingBalance, row.EarnedDays, row.TakenDays, row.CompensatedDays, row.AccumulatedDays })
            .ToListAsync(cancellationToken);
        var legales = rows.FirstOrDefault(row => row.BagType == VacationLedgerCategory.Legales);
        var vencidas = rows.FirstOrDefault(row => row.BagType == VacationLedgerCategory.LegalesVencidas);

        var vinculo = await ResolveVinculoAsync(db, input.EmployeeId, cancellationToken);
        var linked = await SumLinkedPurchaseAsync(db, input.EmployeeId, key, input.Id, cancellationToken);
        var delta = (input.DocumentoFirmado ? input.DiasComprados : 0m) - linked;

        var saldoActual = legales?.PendingBalance ?? 0m;
        var saldoProyectado = saldoActual - delta;
        var global = await GetSaldoGlobalAsync(db, input.EmployeeId, cancellationToken);
        var conflicts = delta > 0m
            ? await GetConflictosPlanificacionAsync(
                db, input.EmployeeId, vinculo, global - delta, cancellationToken)
            : [];

        var eligible = error is null && conflicts.Count == 0;
        return new RemuneracionSimulacionDto(
            RemuneracionSimulacionKind.Compra,
            input.EmployeeId,
            key,
            legales?.EarnedDays ?? 0m,
            legales?.TakenDays ?? 0m,
            Math.Max(0m, (legales?.CompensatedDays ?? 0m) + delta),
            vencidas?.AccumulatedDays ?? 0m,
            saldoActual,
            saldoProyectado,
            saldoProyectado - saldoActual,
            eligible,
            eligible ? "Elegible para contabilizar." : "No elegible: revisa las advertencias.",
            warnings,
            conflicts);
    }

    public async Task<RemuneracionSimulacionDto> SimularConvenioAsync(
        ConvenioAcumulacionInput input,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var key = input.PeriodoAcumulado?.Trim() ?? string.Empty;
        var warnings = new List<string>();

        var basic = await ValidateAsync(
            db, input.EmployeeId, input.PeriodoAcumulado, input.DiasAcumulados, input.FechaDocumento,
            input.Estado, EstadosRemuneracion.Convenio, cancellationToken);
        var error = basic ?? await ValidateConvenioAsync(db, input, key, cancellationToken);
        if (error is not null) warnings.Add(error);

        var rows = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == input.EmployeeId
                          && row.IsCurrent
                          && row.Period == key
                          && (row.BagType == VacationLedgerCategory.Legales
                              || row.BagType == VacationLedgerCategory.LegalesVencidas))
            .Select(row => new { row.BagType, row.PendingBalance, row.EarnedDays, row.TakenDays, row.CompensatedDays, row.AccumulatedDays })
            .ToListAsync(cancellationToken);
        var legales = rows.FirstOrDefault(row => row.BagType == VacationLedgerCategory.Legales);
        var vencidas = rows.FirstOrDefault(row => row.BagType == VacationLedgerCategory.LegalesVencidas);

        var linked = input.Id is { } convenioId
            ? await db.VacationMovements.AsNoTracking()
                .Where(movement => movement.EmployeeId == input.EmployeeId
                                   && movement.Period == key
                                   && movement.State == VacationMovementState.Vigente
                                   && movement.ReferenceType == TipoReferenciaConvenio
                                   && movement.ReferenceId == convenioId)
                .SumAsync(movement => (decimal?)movement.Days, cancellationToken) ?? 0m
            : 0m;
        var delta = (input.DocumentoFirmado ? input.DiasAcumulados : 0m) - linked;

        var saldoActual = rows.Sum(row => row.PendingBalance);
        var eligible = error is null;
        return new RemuneracionSimulacionDto(
            RemuneracionSimulacionKind.Convenio,
            input.EmployeeId,
            key,
            legales?.EarnedDays ?? 0m,
            legales?.TakenDays ?? 0m,
            legales?.CompensatedDays ?? 0m,
            Math.Max(0m, (vencidas?.AccumulatedDays ?? 0m) + delta),
            saldoActual,
            saldoActual,
            0m,
            eligible,
            eligible ? "Elegible para contabilizar." : "No elegible: revisa las advertencias.",
            warnings,
            []);
    }

    public async Task<IReadOnlyList<OperacionHistoricaDiagnosticoDto>> GetDiagnosticoHistoricoAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var movements = await db.VacationMovements.AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);
        var active = movements.Where(movement => movement.State == VacationMovementState.Vigente).ToList();
        var ledger = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .ToListAsync(cancellationToken);

        var relevant = active.Where(IsHistoricalRelevant).ToList();
        var suspensions = relevant
            .Where(movement => IsSuspense(movement) && movement.Days < 0m)
            .ToList();
        var netos = relevant
            .Where(movement => IsC4Evidence(movement) && movement.Days < 0m)
            .ToList();
        var duplicateIds = new HashSet<int>();
        foreach (var suspension in suspensions)
        {
            var match = netos.FirstOrDefault(neto =>
                !neto.ReversalOfMovementId.HasValue
                && !suspension.ReversalOfMovementId.HasValue
                && Math.Abs(Math.Abs(neto.Days) - Math.Abs(suspension.Days)) <= 0.01m);
            if (match is not null)
            {
                duplicateIds.Add(suspension.Id);
                duplicateIds.Add(match.Id);
            }
        }

        var suggestedPeriod = SuggestPeriod(ledger);
        var result = new List<OperacionHistoricaDiagnosticoDto>(relevant.Count);
        foreach (var movement in relevant.OrderBy(item => item.Period).ThenBy(item => item.Id))
        {
            var (state, detail) = ClassifyHistorical(movement, duplicateIds);
            var suggested = string.IsNullOrWhiteSpace(movement.Period) && state == DiagnosticoHistoricoEstado.PendienteImputacion
                ? suggestedPeriod
                : null;

            result.Add(new OperacionHistoricaDiagnosticoDto(
                movement.Id,
                movement.EmployeeId,
                movement.Period,
                movement.Type,
                movement.Bag,
                movement.Days,
                movement.ReferenceType,
                movement.ReferenceId,
                movement.SourceRecordKey,
                movement.SourceSystem,
                movement.PostingKey,
                state,
                detail,
                suggested));
            }

        var movementTotal = active.Sum(movement => movement.Days);
        var ledgerTotal = ledger.Sum(row => row.PendingBalance);
        if (Math.Abs(movementTotal - ledgerTotal) > 0.01m)
        {
            result.Add(new OperacionHistoricaDiagnosticoDto(
                0,
                employeeId,
                null,
                "Diferencia",
                null,
                movementTotal - ledgerTotal,
                null,
                null,
                null,
                null,
                null,
                DiagnosticoHistoricoEstado.DiferenciaFuentes,
                $"Los movimientos suman {movementTotal:0.##} y el Ledger vigente suma {ledgerTotal:0.##}. " +
                "Es una observación para revisión; no se aplica ajuste automático.",
                suggestedPeriod));
        }

        return result;
    }

    public Task<ConciliacionHistoricaInventarioDto> GetInventarioHistoricoAsync(
        CancellationToken cancellationToken = default) =>
        historicalConciliation is null
            ? Task.FromResult(EmptyHistoricalInventory())
            : historicalConciliation.BuildAsync(simulation: false, cancellationToken);

    public Task<ConciliacionHistoricaInventarioDto> SimularIncorporacionHistoricaAsync(
        CancellationToken cancellationToken = default) =>
        historicalConciliation is null
            ? Task.FromResult(EmptyHistoricalInventory())
            : historicalConciliation.BuildAsync(simulation: true, cancellationToken);

    public Task<ConciliacionHistoricaInventarioDto> SimularConciliacionHistoricaAsync(
        CancellationToken cancellationToken = default) =>
        SimularIncorporacionHistoricaAsync(cancellationToken);

    private static ConciliacionHistoricaInventarioDto EmptyHistoricalInventory() =>
        new(
            [],
            new ConciliacionHistoricaResumenDto(
                [], [], 0, 0m, 0, 0, 0, 0, 0, 0, 0m, 0, 0, 0, 0, 0, 0m),
            ["El inventario histórico no está disponible en este entorno."],
            EsSimulacion: true);

    public async Task<ConciliacionHistoricaSimulacionDto> SimularConciliacionHistoricaAsync(
        ConciliacionHistoricaInput input,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var warnings = new List<string>();
        var after = input.PeriodoDestino?.Trim() ?? string.Empty;
        var before = await GetSaldoGlobalAsync(db, input.EmployeeId, cancellationToken);

        var movement = await db.VacationMovements.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == input.MovementId
                                         && item.EmployeeId == input.EmployeeId,
                cancellationToken);
        if (movement is null || movement.State != VacationMovementState.Vigente)
        {
            return new ConciliacionHistoricaSimulacionDto(
                false, DiagnosticoHistoricoEstado.EvidenciaInsuficiente,
                "El movimiento no existe o no está vigente.", input.MovementId, null, after,
                before, before, 0m, warnings);
        }

        if (movement.Type is not (VacationMovementType.Compensacion or VacationMovementType.Compensadas))
        {
            return new ConciliacionHistoricaSimulacionDto(
                false, DiagnosticoHistoricoEstado.EvidenciaInsuficiente,
                "Solo se concilian compensaciones/compras históricas.", movement.Id, movement.Period, after,
                before, before, 0m, warnings);
        }

        if (!string.IsNullOrWhiteSpace(movement.Period)
            && string.Equals(movement.Period, after, StringComparison.OrdinalIgnoreCase))
        {
            return new ConciliacionHistoricaSimulacionDto(
                false, DiagnosticoHistoricoEstado.Contabilizada,
                $"El movimiento ya está imputado a {movement.Period}; no se vuelve a contabilizar.",
                movement.Id, movement.Period, after, before, before, 0m, warnings);
        }

        warnings.Add("La reimputación reasigna el asiento existente; no crea un segundo descuento.");
        warnings.Add("No se infiere el período de origen a partir de period_start_date de Buk.");
        warnings.Add("Requiere que Remuneraciones confirme el período con evidencia documental.");

        var lacksEvidence = string.IsNullOrWhiteSpace(movement.ReferenceType)
                            && movement.ReferenceId is null
                            && string.IsNullOrWhiteSpace(movement.PostingKey);
        var hasConciliation = await db.Conciliaciones.AsNoTracking()
            .AnyAsync(row => row.EmployeeId == input.EmployeeId, cancellationToken);
        if (hasConciliation)
        {
            warnings.Add("Existen conciliaciones vigentes para el colaborador; se presenta como observación.");
        }

        var eligible = !lacksEvidence;
        var state = !eligible
            ? DiagnosticoHistoricoEstado.EvidenciaInsuficiente
            : hasConciliation
                ? DiagnosticoHistoricoEstado.DiferenciaFuentes
                : DiagnosticoHistoricoEstado.PendienteImputacion;

        var detail = !eligible
            ? "Falta evidencia documental suficiente; la operación queda pendiente de revisión."
            : hasConciliation
                ? "La simulación preserva el saldo global, pero hay conciliaciones que requieren revisión antes de aplicar."
                : "La simulación preserva el saldo global; lista para revisión y confirmación de Remuneraciones.";

        return new ConciliacionHistoricaSimulacionDto(
            eligible && !hasConciliation,
            state,
            detail,
            movement.Id,
            movement.Period,
            after,
            before,
            before,
            0m,
            warnings);
    }

    private static bool IsHistoricalRelevant(VacationMovement movement)
    {
        if (movement.ReversalOfMovementId is not null) return false;
        if (movement.Type is VacationMovementType.Compensacion or VacationMovementType.Compensadas) return true;
        if (movement.ReferenceType is TipoReferenciaCompra or TipoReferenciaConvenio) return true;
        return IsSuspense(movement) || IsC4Evidence(movement)
               || string.Equals(movement.SourceRecordKey, VacationOpeningComponent.Compensaciones, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSuspense(VacationMovement movement) =>
        string.Equals(movement.SourceRecordKey, VacationOpeningComponent.Suspense, StringComparison.OrdinalIgnoreCase)
        || (movement.Type == VacationMovementType.Compensacion && string.IsNullOrWhiteSpace(movement.Period));

    private static bool IsC4Evidence(VacationMovement movement) =>
        (movement.SourceRecordKey ?? string.Empty)
        .StartsWith("C4Evidence:", StringComparison.OrdinalIgnoreCase);

    private static (string State, string Detail) ClassifyHistorical(
        VacationMovement movement,
        IReadOnlySet<int> duplicateIds)
    {
        if (duplicateIds.Contains(movement.Id))
        {
            return (DiagnosticoHistoricoEstado.PosibleDuplicidad,
                "Días negativos con otra evidencia del mismo importe. Verificar si es duplicidad contable " +
                "o solo de evidencia antes de conciliar.");
        }

        if (IsSuspense(movement))
        {
            return (DiagnosticoHistoricoEstado.PendienteImputacion,
                "Compensación sin período. Requiere identificar el período vacacional correcto.");
        }

        if (IsC4Evidence(movement))
        {
            return string.IsNullOrWhiteSpace(movement.Period)
                ? (DiagnosticoHistoricoEstado.EvidenciaInsuficiente,
                    "Evidencia C4 sin período; no se puede vincular automáticamente.")
                : (DiagnosticoHistoricoEstado.PendienteVinculacion,
                    "Evidencia C4 con período. Puede vincularse a un acuerdo/convenio sin repetir el efecto.");
        }

        if (movement.ReferenceType == TipoReferenciaCompra)
        {
            return (DiagnosticoHistoricoEstado.Contabilizada,
                "Compra ya vinculada a un acuerdo de compra.");
        }

        if (movement.Type == VacationMovementType.Compensacion)
        {
            return movement.ReferenceId is null
                ? (DiagnosticoHistoricoEstado.PendienteVinculacion,
                    "Compensación con período pero sin acuerdo vinculado.")
                : (DiagnosticoHistoricoEstado.Contabilizada,
                    "Compensación ya vinculada a un documento.");
        }

        return (DiagnosticoHistoricoEstado.Contabilizada,
            "Operación ya contabilizada en el Ledger vigente.");
    }

    private static string? SuggestPeriod(IReadOnlyList<VacationLedgerFinal> ledger) =>
        ledger
            .Where(row => row.BagType == VacationLedgerCategory.Legales && row.PendingBalance > 0.01m)
            .OrderByDescending(row => row.Period, StringComparer.OrdinalIgnoreCase)
            .Select(row => row.Period)
            .FirstOrDefault(period => !string.IsNullOrWhiteSpace(period));

    private static async Task<string?> ValidateAsync(
        IbrDbContext db,
        int employeeId,
        string? periodo,
        decimal dias,
        DateOnly fechaDocumento,
        string? estado,
        IReadOnlyList<string> estadosValidos,
        CancellationToken cancellationToken)
    {
        if (employeeId <= 0) return "Selecciona un empleado de la lista antes de guardar.";

        if (!await db.Employees.AnyAsync(employee => employee.EmployeeId == employeeId, cancellationToken))
        {
            return "El empleado seleccionado ya no existe. Búscalo de nuevo por nombre o DNI.";
        }

        if (string.IsNullOrWhiteSpace(periodo)) return "El periodo es obligatorio.";
        if (periodo.Trim().Length > 20) return "El periodo no puede superar los 20 caracteres.";
        if (dias <= 0) return "Los días deben ser mayores que cero.";
        if (dias > MaxDias) return $"Los días no pueden superar {MaxDias:N2}.";
        if (fechaDocumento == default) return "La fecha del documento es obligatoria.";

        if (string.IsNullOrWhiteSpace(estado)) return "El estado es obligatorio.";
        if (!estadosValidos.Contains(estado.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return $"El estado «{estado}» no es válido. Usa: {string.Join(", ", estadosValidos)}.";
        }

        return null;
    }

    /// <summary>
    /// Guarda el cambio local y, en la misma transacción, sobrescribe el Historial Corregido (C4).
    /// Si algo falla, rollback: nunca queda una compra/convenio sin su reflejo en C4. La transacción
    /// corre dentro de la estrategia de ejecución: con reintentos habilitados, EF des-hace y vuelve
    /// a aplicar los SaveChanges del intento fallido antes de reintentar el lote completo.
    /// </summary>
    private static async Task<SaveResult> SaveWithLedgerAsync(
        IbrDbContext db,
        Func<Task> applyLedger,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await applyLedger();
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return SaveResult.Ok();
            }
            catch (DbUpdateException)
            {
                return SaveResult.Fail(errorMessage);
            }
        });
    }

    private async Task SyncConvenioV2Async(
        IbrDbContext db,
        int employeeId,
        string? period,
        CancellationToken cancellationToken)
    {
        if (employeeId <= 0 || string.IsNullOrWhiteSpace(period)) return;
        var key = period.Trim();
        await VacationC4EvidenceIncorporation.EnsureAsync(
            db, [employeeId], clock.PeruToday(), clock.UtcStamp(), cancellationToken, writeGuard);

        // Un documento no firmado no se contabiliza: el Ledger solo refleja convenios firmados.
        var desired = await db.ConveniosAcumulacion
            .Where(item => item.EmployeeId == employeeId
                           && item.PeriodoAcumulado == key
                           && item.Estado != "Anulado"
                           && !item.EsHistorico
                           && item.DocumentoFirmado)
            .SumAsync(item => (decimal?)item.DiasAcumulados, cancellationToken) ?? 0m;

        var active = await db.VacationMovements
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.Period == key
                               && movement.State == VacationMovementState.Vigente
                               && movement.Type == VacationMovementType.Vencimiento
                               && movement.Bag == VacationMovementBag.LegalesVencidas
                               && movement.ReferenceType == TipoReferenciaConvenio)
            .ToListAsync(cancellationToken);

        var recognized = active.Sum(movement => movement.Days);
        if (desired < recognized)
        {
            await ReverseAgreementMovementsAsync(db, active, cancellationToken);
            recognized = 0m;
        }

        if (desired > recognized + 0.01m)
        {
            var convenioId = await db.ConveniosAcumulacion
                .Where(item => item.EmployeeId == employeeId
                               && item.PeriodoAcumulado == key
                               && item.Estado != "Anulado")
                .Select(item => (int?)item.Id)
                .FirstOrDefaultAsync(cancellationToken);
            var now = clock.UtcStamp();
            var vinculo = await ResolveVinculoAsync(db, employeeId, cancellationToken);
            db.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Vencimiento,
                Bag = VacationMovementBag.LegalesVencidas,
                Period = key,
                EarningPeriodId = key,
                Date = clock.PeruToday(),
                Days = desired - recognized,
                VinculoLaboralId = vinculo,
                ReferenceType = TipoReferenciaConvenio,
                ReferenceId = convenioId,
                Reason = "Convenio de acumulación",
                State = VacationMovementState.Vigente,
                CreatedBy = "Remuneraciones",
                CreatedAt = now,
                EsAcumulada = true,
                PostingKey = $"Remuneracion:Convenio:{employeeId}:{key}:{Guid.NewGuid():N}",
                SourceSystem = VacationMovementSource.Ibr,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await VacationOfficialLedgerProjection.SynchronizeAsync(
            db, [employeeId], clock.PeruToday(), clock, cancellationToken);
    }

    private async Task SyncCompraV2Async(
        IbrDbContext db,
        int employeeId,
        string? period,
        CancellationToken cancellationToken)
    {
        if (employeeId <= 0 || string.IsNullOrWhiteSpace(period)) return;
        var key = period.Trim();
        await VacationC4EvidenceIncorporation.EnsureAsync(
            db, [employeeId], clock.PeruToday(), clock.UtcStamp(), cancellationToken, writeGuard);

        // Un documento no firmado no se contabiliza: el Ledger solo refleja compras firmadas.
        var desired = await db.AcuerdosCompra
            .Where(item => item.EmployeeId == employeeId
                           && item.PeriodoComprado == key
                           && item.Estado != "Anulado"
                           && !item.EsHistorico
                           && item.DocumentoFirmado)
            .SumAsync(item => (decimal?)item.DiasComprados, cancellationToken) ?? 0m;

        var active = await db.VacationMovements
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.Period == key
                               && movement.State == VacationMovementState.Vigente
                               && movement.Type == VacationMovementType.Compensacion
                               && movement.ReferenceType == TipoReferenciaCompra)
            .ToListAsync(cancellationToken);

        var recognized = -active.Sum(movement => movement.Days);
        if (desired < recognized)
        {
            await ReverseAgreementMovementsAsync(db, active, cancellationToken);
            recognized = 0m;
        }

        if (desired > recognized + 0.01m)
        {
            var acuerdoId = await db.AcuerdosCompra
                .Where(item => item.EmployeeId == employeeId
                               && item.PeriodoComprado == key
                               && item.Estado != "Anulado")
                .Select(item => (int?)item.Id)
                .FirstOrDefaultAsync(cancellationToken);
            var now = clock.UtcStamp();
            var vinculo = await ResolveVinculoAsync(db, employeeId, cancellationToken);
            db.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Compensacion,
                Bag = VacationMovementBag.Legales,
                Period = key,
                EarningPeriodId = key,
                Date = clock.PeruToday(),
                Days = -(desired - recognized),
                VinculoLaboralId = vinculo,
                ReferenceType = TipoReferenciaCompra,
                ReferenceId = acuerdoId,
                Reason = "Acuerdo de compra",
                State = VacationMovementState.Vigente,
                CreatedBy = "Remuneraciones",
                CreatedAt = now,
                PostingKey = $"Remuneracion:Compra:{employeeId}:{key}:{Guid.NewGuid():N}",
                SourceSystem = VacationMovementSource.Ibr,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await VacationOfficialLedgerProjection.SynchronizeAsync(
            db, [employeeId], clock.PeruToday(), clock, cancellationToken);
    }

    /// <summary>
    /// Reglas de compra: tope acumulado de 15 días por vínculo+período (compras registradas y
    /// compensaciones históricas ya contabilizadas), solo bolsa Legales (nunca Legales_Vencidas para
    /// ese período) y saldo suficiente. También exige resolver conflictos con planificación.
    /// </summary>
    private async Task<string?> ValidateCompraAsync(
        IbrDbContext db,
        AcuerdoCompraInput input,
        string key,
        CancellationToken cancellationToken)
    {
        var vinculo = await ResolveVinculoAsync(db, input.EmployeeId, cancellationToken);

        var otherPurchases = await db.AcuerdosCompra.AsNoTracking()
            .Where(item => item.EmployeeId == input.EmployeeId
                           && item.PeriodoComprado == key
                           && item.Estado != "Anulado"
                           && (input.Id == null || item.Id != input.Id.Value))
            .SumAsync(item => (decimal?)item.DiasComprados, cancellationToken) ?? 0m;

        var historical = await SumHistoricalCompensationsAsync(
            db, input.EmployeeId, key, vinculo, cancellationToken);

        var total = otherPurchases + input.DiasComprados + historical;
        if (total > MaxDiasCompra + 0.01m)
        {
            return $"El máximo acumulado de días comprados por vínculo/período es {MaxDiasCompra:0.##}: " +
                   $"ya hay {otherPurchases + historical:0.##} y la nueva compra suma " +
                   $"{input.DiasComprados:0.##} (total {total:0.##}).";
        }

        var rows = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == input.EmployeeId
                          && row.IsCurrent
                          && row.Period == key
                          && (row.BagType == VacationLedgerCategory.Legales
                              || row.BagType == VacationLedgerCategory.LegalesVencidas))
            .Select(row => new { row.BagType, row.PendingBalance })
            .ToListAsync(cancellationToken);
        var legales = rows.FirstOrDefault(row => row.BagType == VacationLedgerCategory.Legales);
        var vencidas = rows.FirstOrDefault(row => row.BagType == VacationLedgerCategory.LegalesVencidas);

        if ((legales is null || legales.PendingBalance <= 0.01m)
            && vencidas is { PendingBalance: > 0.01m })
        {
            return $"No se permiten nuevas compras sobre Legales_Vencidas en {key}. " +
                   "La compra solo aplica a la bolsa Legales del período seleccionado.";
        }

        var linkedToThis = await SumLinkedPurchaseAsync(
            db, input.EmployeeId, key, input.Id, cancellationToken);
        var desiredSigned = input.DocumentoFirmado ? input.DiasComprados : 0m;
        var additional = Math.Max(0m, desiredSigned - linkedToThis);

        if (legales is not null && additional > 0m && additional > legales.PendingBalance + 0.01m)
        {
            return $"Saldo insuficiente en {key}: disponible {legales.PendingBalance:0.##}, " +
                   $"compra pendiente de aplicar {additional:0.##}.";
        }

        if (additional > 0m)
        {
            var fractionation = vacationFractionation
                                ?? new VacationFractionationService(
                                    dbContextFactory,
                                    clock,
                                    expiredDaysPolicy: null,
                                    new VacationFractionationPolicyService(dbContextFactory, writeGuard, clock),
                                    new VacationFractionationAttributionReader(dbContextFactory));
            var diagnostic = await fractionation.FindAsync(
                input.EmployeeId,
                key,
                vinculo,
                clock.PeruToday(),
                cancellationToken: cancellationToken);

            // Sin política adoptada se conserva la validación histórica del período. La
            // validación estricta de bloque flexible aplica desde que existe una política
            // persistida; el servicio no puede omitirse porque no se haya inyectado.
            if (diagnostic is { IsPolicyPersisted: true })
            {
                if (diagnostic.Policy == VacationFractionationPolicy.ReviewRequired)
                {
                    return $"La política de {key} requiere revisión; no se puede validar la compra flexible.";
                }

                if (additional > diagnostic.PurchasableFlexible + 0.01m)
                {
                    return $"La compra descuenta del bloque flexible de {key}: " +
                           $"disponible {diagnostic.PurchasableFlexible:0.##}, " +
                           $"compra pendiente de aplicar {additional:0.##}.";
                }
            }
        }

        if (additional > 0m)
        {
            var global = await GetSaldoGlobalAsync(db, input.EmployeeId, cancellationToken);
            var conflicts = await GetConflictosPlanificacionAsync(
                db, input.EmployeeId, vinculo, global - additional, cancellationToken);
            if (conflicts.Count > 0)
            {
                var detail = string.Join(" ", conflicts.Select(conflict => conflict.Detalle));
                return "La compra deja sin cobertura compromisos de planificación: " + detail +
                       " Resuelve el conflicto antes de contabilizar.";
            }
        }

        return null;
    }

    /// <summary>El convenio no tiene tope de 15; solo protege saldo del período sin reducirlo.</summary>
    private static async Task<string?> ValidateConvenioAsync(
        IbrDbContext db,
        ConvenioAcumulacionInput input,
        string key,
        CancellationToken cancellationToken)
    {
        var pendientes = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == input.EmployeeId
                          && row.IsCurrent
                          && row.Period == key
                          && (row.BagType == VacationLedgerCategory.Legales
                              || row.BagType == VacationLedgerCategory.LegalesVencidas))
            .Select(row => (decimal?)row.PendingBalance)
            .ToListAsync(cancellationToken);
        if (pendientes.Count == 0) return null;

        var disponible = pendientes.Sum(value => value ?? 0m);

        // El convenio no reduce el pendiente: el total protegido se compara contra el saldo del
        // período, no contra un remanente tras protecciones previas. Así un mismo saldo no queda
        // cubierto dos veces.
        if (input.DiasAcumulados > disponible + 0.01m)
        {
            return $"Los días protegidos ({input.DiasAcumulados:0.##}) superan el saldo del período " +
                   $"({disponible:0.##}) en {key}.";
        }

        return null;
    }

    private static async Task<decimal> SumHistoricalCompensationsAsync(
        IbrDbContext db,
        int employeeId,
        string key,
        string? vinculo,
        CancellationToken cancellationToken)
    {
        var query = db.VacationMovements.AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.Period == key
                               && movement.State == VacationMovementState.Vigente
                               && movement.Type == VacationMovementType.Compensacion
                               && movement.ReferenceType != TipoReferenciaCompra
                               && movement.Days < 0m);
        if (!string.IsNullOrWhiteSpace(vinculo))
        {
            query = query.Where(movement =>
                movement.VinculoLaboralId == null || movement.VinculoLaboralId == vinculo);
        }

        return await query.SumAsync(movement => (decimal?)-movement.Days, cancellationToken) ?? 0m;
    }

    private static async Task<decimal> SumLinkedPurchaseAsync(
        IbrDbContext db,
        int employeeId,
        string key,
        int? acuerdoId,
        CancellationToken cancellationToken)
    {
        if (acuerdoId is not { } id) return 0m;

        return await db.VacationMovements.AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.Period == key
                               && movement.State == VacationMovementState.Vigente
                               && movement.Type == VacationMovementType.Compensacion
                               && movement.ReferenceType == TipoReferenciaCompra
                               && movement.ReferenceId == id)
            .SumAsync(movement => (decimal?)-movement.Days, cancellationToken) ?? 0m;
    }

    private static async Task<decimal> GetSaldoGlobalAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken) =>
        await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .SumAsync(row => (decimal?)row.PendingBalance, cancellationToken) ?? 0m;

    /// <summary>
    /// Reservas/planificaciones aprobadas que quedarían sin cobertura si el saldo global del vínculo
    /// bajara a <paramref name="saldoProyectado"/>. Solo informa: no altera planes ni solicitudes.
    /// </summary>
    private async Task<IReadOnlyList<ConflictoPlanificacionDto>> GetConflictosPlanificacionAsync(
        IbrDbContext db,
        int employeeId,
        string? vinculo,
        decimal saldoProyectado,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(vinculo)) return [];

        var reservations = await VacationReservationBuilder.BuildAsync(
            db, [employeeId], clock.PeruToday(), vinculo, null, cancellationToken);
        if (reservations.Count == 0) return [];

        var reservedByRequest = reservations
            .GroupBy(reservation => reservation.VacationId)
            .ToDictionary(group => group.Key, group => group.Sum(reservation => reservation.Days));
        var totalReserved = reservedByRequest.Values.Sum();
        var shortage = totalReserved - Math.Max(0m, saldoProyectado);
        if (shortage <= 0.01m) return [];

        var requestIds = reservedByRequest.Keys.ToList();
        var requests = await db.VacationRequests.AsNoTracking()
            .Where(request => requestIds.Contains(request.VacationId))
            .Select(request => new { request.VacationId, request.StartDate, request.EndDate })
            .ToListAsync(cancellationToken);

        var remaining = shortage;
        var conflicts = new List<ConflictoPlanificacionDto>();
        foreach (var request in requests.OrderBy(item => item.StartDate))
        {
            if (remaining <= 0.01m) break;
            var reserved = reservedByRequest.GetValueOrDefault(request.VacationId);
            var uncovered = Math.Min(reserved, remaining);
            remaining -= uncovered;

            conflicts.Add(new ConflictoPlanificacionDto(
                request.VacationId,
                request.StartDate,
                request.EndDate,
                reserved,
                uncovered,
                $"La solicitud {request.VacationId} reserva {reserved:0.##} día(s) y quedarían " +
                $"{uncovered:0.##} sin cobertura."));
        }

        return conflicts;
    }

    private static async Task<string?> ResolveVinculoAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken)
    {
        var hireDate = await db.Employees
            .AsNoTracking()
            .Where(employee => employee.EmployeeId == employeeId)
            .Select(employee => employee.HireDate)
            .FirstOrDefaultAsync(cancellationToken);
        return hireDate is { } hire
            ? Ibr.Application.Ceses.CesesClaves.VinculoLaboralId(employeeId, hire)
            : null;
    }

    private async Task ReverseAgreementMovementsAsync(
        IbrDbContext db,
        IReadOnlyList<VacationMovement> active,
        CancellationToken cancellationToken)
    {
        if (active.Count == 0) return;

        var ids = active.Select(movement => movement.Id).ToList();
        var alreadyReversed = await db.VacationMovements
            .Where(movement => movement.ReversalOfMovementId != null
                               && ids.Contains(movement.ReversalOfMovementId.Value)
                               && movement.State == VacationMovementState.Vigente)
            .Select(movement => movement.ReversalOfMovementId!.Value)
            .ToListAsync(cancellationToken);
        var reversed = alreadyReversed.ToHashSet();
        var now = clock.UtcStamp();

        foreach (var movement in active.Where(item => !reversed.Contains(item.Id)))
        {
            db.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = movement.EmployeeId,
                Type = movement.Type,
                Bag = movement.Bag,
                Period = movement.Period,
                EarningPeriodId = movement.EarningPeriodId,
                Date = clock.PeruToday(),
                Days = -movement.Days,
                ReferenceType = movement.ReferenceType,
                ReferenceId = movement.ReferenceId,
                Reason = "Reverso por actualización de gestión local",
                State = VacationMovementState.Vigente,
                CreatedBy = "Remuneraciones",
                CreatedAt = now,
                EsAcumulada = movement.EsAcumulada,
                VinculoLaboralId = movement.VinculoLaboralId,
                PostingKey = $"Remuneracion:Reverso:{movement.Id}:{Guid.NewGuid():N}",
                ReversalOfMovementId = movement.Id,
                SourceSystem = VacationMovementSource.Ibr,
                Confidence = movement.Confidence,
            });
        }
    }
}