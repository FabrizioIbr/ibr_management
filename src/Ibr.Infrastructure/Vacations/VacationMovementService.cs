using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Libro de movimientos de vacaciones. No lee <c>Vacaciones_LedgerFinal</c> ni
/// <c>Vacaciones_ApiBuk</c>: el saldo se calcula sumando los asientos vigentes.
/// Traspasos y vencimientos se escriben como par de filas con la misma referencia; toda
/// escritura pasa por <see cref="IImpersonationWriteGuard"/>.
/// </summary>
public sealed class VacationMovementService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IImpersonationWriteGuard writeGuard,
    TimeProvider clock) : IVacationMovementService
{
    public async Task<VacationMovementBalanceDto> GetBalanceAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var rows = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente)
            .Select(movement => new { movement.Period, movement.Bag, movement.Days })
            .ToListAsync(cancellationToken);

        var lines = rows
            .GroupBy(row => new { row.Period, row.Bag })
            .Select(group => new VacationMovementBalanceLineDto(
                group.Key.Period,
                group.Key.Bag,
                group.Sum(row => row.Days)))
            .OrderBy(line => line.Period)
            .ThenBy(line => line.Bag)
            .ToList();

        return new VacationMovementBalanceDto(employeeId, lines.Sum(line => line.Days), lines);
    }

    public async Task<VacationMovementDto> RegistrarDevengoAsync(
        VacationAccrualInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        EnsureBag(input.Bag);
        if (input.Days <= 0) throw new InvalidOperationException("El devengo debe ser mayor que cero.");

        var movement = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Devengo,
            Bag = input.Bag,
            Period = input.Period,
            Date = input.Date,
            Days = input.Days,
            ReferenceType = input.ReferenceType,
            ReferenceId = input.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };

        return await SaveSingleAsync(movement, cancellationToken);
    }

    public async Task<VacationMovementDto> RegistrarGoceAsync(
        VacationGoceInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (input.Days <= 0) throw new InvalidOperationException("El goce debe ser mayor que cero.");
        if (input.Bag is not null) EnsureBag(input.Bag);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var request = await db.VacationRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.VacationId == input.VacationId, cancellationToken);
        if (request is null)
            throw new InvalidOperationException($"La solicitud {input.VacationId} no existe.");
        if (request.EmployeeId != input.EmployeeId)
            throw new InvalidOperationException("La solicitud no pertenece al empleado indicado.");

        var alreadyMoved = await db.VacationMovements
            .AsNoTracking()
            .AnyAsync(movement => movement.ReferenceType == VacationMovementReference.Solicitud
                                  && movement.ReferenceId == input.VacationId
                                  && movement.Type == VacationMovementType.Goce
                                  && movement.State == VacationMovementState.Vigente,
                cancellationToken);
        if (alreadyMoved)
            throw new InvalidOperationException(
                $"La solicitud {input.VacationId} ya tiene un Goce vigente: solo se permite uno.");

        var movement = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = input.Bag,
            Period = input.Period,
            Date = input.Date,
            Days = -input.Days,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = input.VacationId,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };

        db.VacationMovements.Add(movement);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(movement);
    }

    public async Task<VacationMovementPairDto> RegistrarTraspasoAsync(
        VacationTransferInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        ValidateMagnitude(input.Days, "traspaso");
        EnsureBag(input.OriginBag);
        EnsureBag(input.DestinationBag);
        if (string.Equals(input.OriginBag, input.DestinationBag, StringComparison.Ordinal)
            && string.Equals(input.OriginPeriod, input.DestinationPeriod, StringComparison.Ordinal))
            throw new InvalidOperationException("El traspaso debe cambiar de bolsa o de periodo.");
        if (string.IsNullOrWhiteSpace(input.ReferenceType))
            throw new InvalidOperationException("El traspaso exige una referencia.");

        var origin = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Traspaso,
            Bag = input.OriginBag,
            Period = input.OriginPeriod,
            Date = input.Date,
            Days = -input.Days,
            ReferenceType = input.ReferenceType,
            ReferenceId = input.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };
        var destination = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Traspaso,
            Bag = input.DestinationBag,
            Period = input.DestinationPeriod,
            Date = input.Date,
            Days = input.Days,
            ReferenceType = input.ReferenceType,
            ReferenceId = input.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = origin.CreatedAt,
        };

        return await SavePairAsync(origin, destination, cancellationToken);
    }

    public async Task<VacationMovementPairDto> RegistrarVencimientoAsync(
        VacationExpirationInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        ValidateMagnitude(input.Days, "vencimiento");
        if (!string.Equals(input.OriginPeriod, input.DestinationPeriod, StringComparison.Ordinal))
            throw new InvalidOperationException(
                "El vencimiento mueve días del mismo periodo: Legales -> Legales_Vencidas.");

        var origin = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Vencimiento,
            Bag = VacationMovementBag.Legales,
            Period = input.OriginPeriod,
            Date = input.Date,
            Days = -input.Days,
            ReferenceType = VacationMovementReference.Vencimiento,
            ReferenceId = input.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };
        var destination = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Vencimiento,
            Bag = VacationMovementBag.LegalesVencidas,
            Period = input.DestinationPeriod,
            Date = input.Date,
            Days = input.Days,
            ReferenceType = VacationMovementReference.Vencimiento,
            ReferenceId = input.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = origin.CreatedAt,
        };

        return await SavePairAsync(origin, destination, cancellationToken);
    }

    public async Task<VacationMovementDto> RegistrarCompensacionAsync(
        VacationCompensationInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        ValidateMagnitude(input.Days, "compensación");
        if (!string.Equals(input.Bag, VacationMovementBag.Legales, StringComparison.Ordinal))
            throw new InvalidOperationException("La compensación solo se admite en la bolsa Legales.");

        string referenceType;
        int? referenceId;

        if (input.AcuerdoCompraId is { } acuerdoId)
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var exists = await db.AcuerdosCompra
                .AsNoTracking()
                .AnyAsync(acuerdo => acuerdo.Id == acuerdoId && acuerdo.EmployeeId == input.EmployeeId,
                    cancellationToken);
            if (!exists)
                throw new InvalidOperationException(
                    $"El acuerdo de compra {acuerdoId} no existe para el empleado {input.EmployeeId}.");

            referenceType = "Compra";
            referenceId = acuerdoId;
        }
        else
        {
            referenceType = input.VacationId is null
                ? VacationMovementReference.Manual
                : VacationMovementReference.Solicitud;
            referenceId = input.VacationId;
        }

        var movement = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Compensacion,
            Bag = VacationMovementBag.Legales,
            Period = input.Period,
            Date = input.Date,
            Days = -input.Days,
            ReferenceType = referenceType,
            ReferenceId = referenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };

        return await SaveSingleAsync(movement, cancellationToken);
    }

    public async Task<VacationMovementDto> RegistrarAjusteGanadasAsync(
        VacationGanadasAdjustmentInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (input.Days == 0m)
            throw new InvalidOperationException("El ajuste de ganadas no puede ser cero.");

        var movement = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = input.Days > 0m ? VacationMovementType.Devengo : VacationMovementType.Ajuste,
            Bag = VacationMovementBag.Legales,
            Period = input.Period,
            Date = input.Date,
            Days = input.Days,
            ReferenceType = VacationMovementReference.Manual,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };

        return await SaveSingleAsync(movement, cancellationToken);
    }

    public async Task<VacationMovementDto> AnularAsync(
        int movementId,
        VacationVoidInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Motivo))
            throw new InvalidOperationException("La anulación exige un motivo.");
        if (string.IsNullOrWhiteSpace(input.AnuladoPor))
            throw new InvalidOperationException("La anulación exige el autor.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var movement = await db.VacationMovements
            .FirstOrDefaultAsync(item => item.Id == movementId, cancellationToken);
        if (movement is null)
            throw new InvalidOperationException($"El movimiento {movementId} no existe.");
        if (movement.State == VacationMovementState.Anulado)
            throw new InvalidOperationException($"El movimiento {movementId} ya está anulado.");

        movement.State = VacationMovementState.Anulado;
        movement.VoidedBy = input.AnuladoPor;
        movement.VoidedAt = clock.UtcStamp();
        movement.VoidReason = input.Motivo;

        await db.SaveChangesAsync(cancellationToken);
        return ToDto(movement);
    }

    public async Task<VacationMovementDto> ReasignarGoceAsync(
        int vacationId,
        VacationReassignmentInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Motivo))
            throw new InvalidOperationException("La reasignación exige un motivo.");
        if (string.IsNullOrWhiteSpace(input.ReasignadoPor))
            throw new InvalidOperationException("La reasignación exige el autor.");
        if (input.Asignaciones.Count == 0)
            throw new InvalidOperationException("La reasignación exige al menos una bolsa de destino.");
        foreach (var allocation in input.Asignaciones)
        {
            ValidateMagnitude(allocation.Days, "reasignación");
            EnsureBag(allocation.Bag);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var request = await db.VacationRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.VacationId == vacationId, cancellationToken)
            ?? throw new InvalidOperationException($"La solicitud {vacationId} no existe.");

        var previous = await db.VacationMovements
            .FirstOrDefaultAsync(movement => movement.EmployeeId == request.EmployeeId
                                             && movement.Type == VacationMovementType.Goce
                                             && movement.ReferenceType == VacationMovementReference.Solicitud
                                             && movement.ReferenceId == vacationId
                                             && movement.State == VacationMovementState.Vigente,
                cancellationToken);
        if (previous is null)
            throw new InvalidOperationException($"La solicitud {vacationId} no tiene un Goce vigente.");

        var available = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == request.EmployeeId
                               && movement.State == VacationMovementState.Vigente
                               && movement.Id != previous.Id)
            .Select(movement => new { movement.Bag, movement.Period, movement.Days })
            .ToListAsync(cancellationToken);

        foreach (var allocation in input.Asignaciones)
        {
            if (string.Equals(allocation.Bag, VacationMovementBag.Adelantada, StringComparison.Ordinal))
                continue;

            var saldo = available
                .Where(movement => movement.Bag == allocation.Bag
                                   && (allocation.Period is null || movement.Period == allocation.Period))
                .Sum(movement => movement.Days);
            if (saldo < allocation.Days)
                throw new InvalidOperationException(
                    $"Saldo insuficiente en {allocation.Bag}/{allocation.Period ?? "todos"}: " +
                    $"disponible {saldo:0.##}, solicitado {allocation.Days:0.##}.");
        }

        var now = clock.UtcStamp();
        var total = input.Asignaciones.Sum(allocation => allocation.Days);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                previous.State = VacationMovementState.Anulado;
                previous.VoidedBy = input.ReasignadoPor;
                previous.VoidedAt = now;
                previous.VoidReason = input.Motivo;
                await db.SaveChangesAsync(cancellationToken);

                var replacement = new VacationMovement
                {
                    EmployeeId = request.EmployeeId,
                    Type = VacationMovementType.Goce,
                    Bag = input.Asignaciones.Count == 1 ? input.Asignaciones[0].Bag : null,
                    Period = input.Asignaciones.Count == 1 ? input.Asignaciones[0].Period : null,
                    Date = input.Date,
                    Days = -total,
                    ReferenceType = VacationMovementReference.Solicitud,
                    ReferenceId = vacationId,
                    Reason = input.Motivo,
                    State = VacationMovementState.Vigente,
                    CreatedBy = input.ReasignadoPor,
                    CreatedAt = now,
                    PreviousMovementId = previous.Id,
                };
                db.VacationMovements.Add(replacement);
                await db.SaveChangesAsync(cancellationToken);

                foreach (var allocation in input.Asignaciones)
                {
                    db.VacationRequestAssignments.Add(new VacationRequestAssignment
                    {
                        VacationId = vacationId,
                        MovementId = replacement.Id,
                        Bag = allocation.Bag,
                        Period = allocation.Period,
                        Days = allocation.Days,
                        CreatedAt = now,
                    });
                }

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return ToDto(replacement);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<VacationMovementDto> MarcarAcumuladaAsync(
        int movementId,
        VacationAccumulatedInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Motivo))
            throw new InvalidOperationException("Marcar acumulada exige un motivo.");
        if (string.IsNullOrWhiteSpace(input.Actor))
            throw new InvalidOperationException("Marcar acumulada exige el autor.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var movement = await db.VacationMovements
            .FirstOrDefaultAsync(item => item.Id == movementId, cancellationToken)
            ?? throw new InvalidOperationException($"El movimiento {movementId} no existe.");

        if (movement.Type != VacationMovementType.Vencimiento
            || movement.Bag != VacationMovementBag.LegalesVencidas)
            throw new InvalidOperationException(
                "Solo una fila de vencimiento en Legales_Vencidas puede marcarse como acumulada.");

        if (movement.EsAcumulada == input.EsAcumulada)
            return ToDto(movement);

        movement.EsAcumulada = input.EsAcumulada;

        await db.SaveChangesAsync(cancellationToken);
        return ToDto(movement);
    }

    public async Task<VacationMovementDto> AceptarSugerenciaAsync(
        VacationSuggestionAcceptInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Actor))
            throw new InvalidOperationException("Aceptar la sugerencia exige autor.");
        if (input.Allocations.Count == 0)
            throw new InvalidOperationException("La sugerencia no tiene asignaciones.");

        foreach (var allocation in input.Allocations)
        {
            ValidateMagnitude(allocation.Days, "sugerencia");
            EnsureBag(allocation.Bag);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var request = await db.VacationRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.VacationId == input.VacationId, cancellationToken)
            ?? throw new InvalidOperationException($"La solicitud {input.VacationId} no existe.");
        if (request.EmployeeId != input.EmployeeId)
            throw new InvalidOperationException("La solicitud no pertenece al empleado indicado.");
        if (!string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Solo se aceptan solicitudes aprobadas.");

        var total = input.Allocations.Sum(allocation => allocation.Days);
        if (Math.Abs(total - request.CalendarDays) > 0.01m)
            throw new InvalidOperationException(
                $"La sugerencia suma {total:0.##} días y la solicitud tiene {request.CalendarDays:0.##}.");

        var alreadyMoved = await db.VacationMovements
            .AsNoTracking()
            .AnyAsync(movement => movement.EmployeeId == input.EmployeeId
                                  && movement.Type == VacationMovementType.Goce
                                  && movement.ReferenceType == VacationMovementReference.Solicitud
                                  && movement.ReferenceId == input.VacationId
                                  && movement.State == VacationMovementState.Vigente,
                cancellationToken);
        if (alreadyMoved)
            throw new InvalidOperationException($"La solicitud {input.VacationId} ya tiene un Goce vigente.");

        var now = clock.UtcStamp();

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var movement = new VacationMovement
                {
                    EmployeeId = input.EmployeeId,
                    Type = VacationMovementType.Goce,
                    Bag = input.Allocations.Count == 1 ? input.Allocations[0].Bag : null,
                    Period = input.Allocations.Count == 1 ? input.Allocations[0].Period : null,
                    Date = input.Date,
                    Days = -total,
                    ReferenceType = VacationMovementReference.Solicitud,
                    ReferenceId = input.VacationId,
                    State = VacationMovementState.Vigente,
                    CreatedBy = input.Actor,
                    CreatedAt = now,
                };
                db.VacationMovements.Add(movement);
                await db.SaveChangesAsync(cancellationToken);

                foreach (var allocation in input.Allocations)
                {
                    db.VacationRequestAssignments.Add(new VacationRequestAssignment
                    {
                        VacationId = input.VacationId,
                        MovementId = movement.Id,
                        Bag = allocation.Bag,
                        Period = allocation.Period,
                        Days = allocation.Days,
                        CreatedAt = now,
                    });
                }

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return ToDto(movement);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<IReadOnlyList<VacationMovementDto>> ConfirmarBorradorAsync(
        int employeeId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(actor))
            throw new InvalidOperationException("Confirmar el borrador exige el correo del usuario.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var drafts = await db.VacationAssignmentDrafts
            .Where(draft => draft.EmployeeId == employeeId)
            .OrderBy(draft => draft.VacationId)
            .ThenBy(draft => draft.Id)
            .ToListAsync(cancellationToken);

        if (drafts.Count == 0)
            throw new InvalidOperationException("No hay líneas en el borrador para confirmar.");

        var requestIds = drafts.Select(draft => draft.VacationId).Distinct().ToList();
        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => requestIds.Contains(request.VacationId))
            .ToListAsync(cancellationToken);

        var goceIds = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.Type == VacationMovementType.Goce
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId != null
                               && movement.State == VacationMovementState.Vigente)
            .Select(movement => movement.ReferenceId!.Value)
            .ToListAsync(cancellationToken);
        var goceSet = goceIds.ToHashSet();

        var available = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente)
            .Select(movement => new { movement.Bag, movement.Period, movement.Days })
            .ToListAsync(cancellationToken);

        var pool = available
            .GroupBy(item => (Bag: item.Bag ?? string.Empty, Period: item.Period ?? string.Empty))
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Days));

        var groups = new List<DraftConfirmation>();
        foreach (var group in drafts.GroupBy(draft => draft.VacationId))
        {
            var request = requests.FirstOrDefault(item => item.VacationId == group.Key)
                ?? throw new InvalidOperationException($"La solicitud {group.Key} no existe.");
            if (request.EmployeeId != employeeId)
                throw new InvalidOperationException($"La solicitud {group.Key} no pertenece al empleado.");
            if (!string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"La solicitud {group.Key} no está aprobada.");
            if (request.RequiereAuditoria == true)
                throw new InvalidOperationException($"La solicitud {group.Key} requiere auditoría y no se puede confirmar.");
            if (goceSet.Contains(group.Key))
                throw new InvalidOperationException($"La solicitud {group.Key} ya tiene un Goce vigente.");

            var lines = group.ToList();
            var total = lines.Sum(line => line.Days);
            if (Math.Abs(total - request.CalendarDays) > 0.01m)
                throw new InvalidOperationException(
                    $"La solicitud {group.Key} tiene {request.CalendarDays:0.##} días y el borrador suma {total:0.##}.");

            foreach (var line in lines)
            {
                ValidateMagnitude(line.Days, "borrador");
                EnsureBag(line.Bag);

                if (line.Bag == VacationMovementBag.Adelantada) continue;

                var key = (Bag: line.Bag, Period: line.Period ?? string.Empty);
                var saldo = pool.GetValueOrDefault(key);
                if (saldo < line.Days)
                    throw new InvalidOperationException(
                        $"Saldo insuficiente en {line.Bag}/{line.Period ?? "sin periodo"}: " +
                        $"disponible {saldo:0.##}, borrador {line.Days:0.##}.");
                pool[key] = saldo - line.Days;
            }

            groups.Add(new DraftConfirmation(request, lines));
        }

        var now = clock.UtcStamp();

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var created = new List<VacationMovementDto>(groups.Count);

                foreach (var group in groups)
                {
                    var total = group.Lines.Sum(line => line.Days);
                    var movement = new VacationMovement
                    {
                        EmployeeId = employeeId,
                        Type = VacationMovementType.Goce,
                        Bag = group.Lines.Count == 1 ? group.Lines[0].Bag : null,
                        Period = group.Lines.Count == 1 ? group.Lines[0].Period : null,
                        Date = group.Request.StartDate,
                        Days = -total,
                        ReferenceType = VacationMovementReference.Solicitud,
                        ReferenceId = group.Request.VacationId,
                        Reason = "Confirmación de borrador",
                        State = VacationMovementState.Vigente,
                        CreatedBy = actor,
                        CreatedAt = now,
                    };

                    db.VacationMovements.Add(movement);
                    await db.SaveChangesAsync(cancellationToken);

                    foreach (var line in group.Lines)
                    {
                        db.VacationRequestAssignments.Add(new VacationRequestAssignment
                        {
                            VacationId = group.Request.VacationId,
                            MovementId = movement.Id,
                            Bag = line.Bag,
                            Period = line.Period,
                            Days = line.Days,
                            CreatedAt = now,
                        });
                    }

                    await db.SaveChangesAsync(cancellationToken);
                    created.Add(ToDto(movement));
                }

                db.VacationAssignmentDrafts.RemoveRange(drafts);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return (IReadOnlyList<VacationMovementDto>)created;
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<IReadOnlyList<VacationMovementDto>> RegistrarAperturaAsync(
        VacationOpeningInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Motivo))
            throw new InvalidOperationException("La apertura exige un motivo.");
        if (string.IsNullOrWhiteSpace(input.Actor))
            throw new InvalidOperationException("La apertura exige el autor.");
        if (input.Lineas.Count == 0)
            throw new InvalidOperationException("La apertura exige al menos una línea de periodo/bolsa.");

        foreach (var line in input.Lineas)
        {
            ValidateMagnitude(line.Days, "apertura");
            EnsureBag(line.Bag);
            if (string.IsNullOrWhiteSpace(line.Period))
                throw new InvalidOperationException("Cada línea de apertura exige un periodo.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var alreadyLoaded = await db.VacationMovements
            .AsNoTracking()
            .AnyAsync(movement => movement.EmployeeId == input.EmployeeId
                                  && movement.ReferenceType == VacationMovementReference.Apertura,
                cancellationToken);
        if (alreadyLoaded)
            throw new InvalidOperationException(
                $"El empleado {input.EmployeeId} ya tiene una apertura cargada; no se duplica.");

        var now = clock.UtcStamp();
        var rows = input.Lineas
            .Select(line => new VacationMovement
            {
                EmployeeId = input.EmployeeId,
                Type = VacationMovementType.Ajuste,
                Bag = line.Bag,
                Period = line.Period,
                Date = input.CutoffDate,
                Days = line.Days,
                ReferenceType = VacationMovementReference.Apertura,
                ReferenceId = null,
                Reason = input.Motivo,
                State = VacationMovementState.Vigente,
                CreatedBy = input.Actor,
                CreatedAt = now,
                EsAcumulada = line.EsAcumulada,
            })
            .ToList();

        db.VacationMovements.AddRange(rows);
        await db.SaveChangesAsync(cancellationToken);
        return rows.Select(ToDto).ToList();
    }

    private async Task<VacationMovementDto> SaveSingleAsync(
        VacationMovement movement,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.VacationMovements.Add(movement);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(movement);
    }

    private async Task<VacationMovementPairDto> SavePairAsync(
        VacationMovement origin,
        VacationMovement destination,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.VacationMovements.AddRange(origin, destination);
        await db.SaveChangesAsync(cancellationToken);
        return new VacationMovementPairDto(ToDto(origin), ToDto(destination));
    }

    private static VacationMovementDto ToDto(VacationMovement movement) =>
        new(movement.Id,
            movement.EmployeeId,
            movement.Type,
            movement.Bag,
            movement.Period,
            movement.Date,
            movement.Days,
            movement.ReferenceType,
            movement.ReferenceId,
            movement.State);

    private static void ValidateMagnitude(decimal days, string operation)
    {
        if (days <= 0)
            throw new InvalidOperationException($"Los días del {operation} deben ser mayores que cero.");
    }

    private static void EnsureBag(string bag)
    {
        if (bag is not (VacationMovementBag.Legales
            or VacationMovementBag.LegalesVencidas
            or VacationMovementBag.Acumuladas
            or VacationMovementBag.Truncas
            or VacationMovementBag.Adelantada))
            throw new InvalidOperationException($"Bolsa desconocida: {bag}.");
    }

    private sealed record DraftConfirmation(
        VacationRequest Request,
        List<VacationAssignmentDraft> Lines);
}
