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

        var movement = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Compensacion,
            Bag = VacationMovementBag.Legales,
            Period = input.Period,
            Date = input.Date,
            Days = -input.Days,
            ReferenceType = input.VacationId is null
                ? VacationMovementReference.Manual
                : VacationMovementReference.Solicitud,
            ReferenceId = input.VacationId,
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
}
