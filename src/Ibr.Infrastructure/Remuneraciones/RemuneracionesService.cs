using Ibr.Application.Auth;
using Ibr.Application.Maestros;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Time;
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
    TimeProvider clock) : IRemuneracionesService
{
    private const decimal MaxDias = 999.99m;
    private const decimal MaxMonto = 99_999_999.99m;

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

        if (input.Id is null)
        {
            var accumulated = await db.LedgerFinales.AsNoTracking()
                .Where(row => row.EmployeeId == input.EmployeeId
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
            if (existing is null) return SaveResult.Fail("El convenio ya no existe. Actualiza el listado e inténtalo de nuevo.");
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
        var existingDays = await db.AcuerdosCompra.AsNoTracking()
            .Where(item => item.EmployeeId == input.EmployeeId
                           && item.PeriodoComprado == key
                           && item.Estado != "Anulado"
                           && (!input.Id.HasValue || item.Id != input.Id.Value))
            .Select(item => (decimal?)item.DiasComprados)
            .FirstOrDefaultAsync(cancellationToken);
        if (existingDays is { } dias)
        {
            return SaveResult.Fail(
                $"No es posible registrar otra compra para {key}: ya existe una con {dias:0.##} día(s). " +
                "Edita o elimina ese registro en Gestión Local antes de continuar.");
        }

        if (input.Id is null)
        {
            var compensated = await db.LedgerFinales.AsNoTracking()
                .Where(row => row.EmployeeId == input.EmployeeId
                              && row.Period == key
                              && row.BagType == VacationLedgerCategory.Legales)
                .Select(row => (decimal?)row.CompensatedDays)
                .FirstOrDefaultAsync(cancellationToken);
            if (compensated is > 0m)
            {
                return SaveResult.Fail(
                    $"No es posible crear una compra para {key}: el Historial ya tiene {compensated:0.##} día(s) en Compensadas. " +
                    "Revisa o ajusta ese valor en el Panel de Control antes de continuar.");
            }
        }

        AcuerdoCompra acuerdo;
        var previousEmployeeId = 0;
        var previousPeriod = string.Empty;
        if (input.Id is { } id)
        {
            var existing = await db.AcuerdosCompra.FirstOrDefaultAsync(acuerdo => acuerdo.Id == id, cancellationToken);
            if (existing is null) return SaveResult.Fail("El acuerdo de compra ya no existe. Actualiza el listado e inténtalo de nuevo.");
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
        if (acuerdo is null) return SaveResult.Fail("El acuerdo de compra ya no existe. Actualiza el listado e inténtalo de nuevo.");

        var employeeId = acuerdo.EmployeeId;
        var period = acuerdo.PeriodoComprado;
        db.AcuerdosCompra.Remove(acuerdo);

        return await SaveWithLedgerAsync(
            db,
            () => SyncCompraV2Async(db, employeeId, period, cancellationToken),
            "No se pudo eliminar el acuerdo de compra.", cancellationToken);
    }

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

        var desired = await db.ConveniosAcumulacion
            .Where(item => item.EmployeeId == employeeId
                           && item.PeriodoAcumulado == key
                           && item.Estado != "Anulado")
            .SumAsync(item => (decimal?)item.DiasAcumulados, cancellationToken) ?? 0m;

        var active = await db.VacationMovements
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.Period == key
                               && movement.State == VacationMovementState.Vigente
                               && movement.Type == VacationMovementType.Vencimiento
                               && movement.Bag == VacationMovementBag.LegalesVencidas
                               && movement.ReferenceType == "Convenio")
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
            db.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Vencimiento,
                Bag = VacationMovementBag.LegalesVencidas,
                Period = key,
                EarningPeriodId = key,
                Date = clock.PeruToday(),
                Days = desired - recognized,
                ReferenceType = "Convenio",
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

        var desired = await db.AcuerdosCompra
            .Where(item => item.EmployeeId == employeeId
                           && item.PeriodoComprado == key
                           && item.Estado != "Anulado")
            .SumAsync(item => (decimal?)item.DiasComprados, cancellationToken) ?? 0m;

        var active = await db.VacationMovements
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.Period == key
                               && movement.State == VacationMovementState.Vigente
                               && movement.Type == VacationMovementType.Compensacion
                               && movement.ReferenceType == "Compra")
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
            db.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Compensacion,
                Bag = VacationMovementBag.Legales,
                Period = key,
                EarningPeriodId = key,
                Date = clock.PeruToday(),
                Days = -(desired - recognized),
                ReferenceType = "Compra",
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