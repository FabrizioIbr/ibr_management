using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Orquesta las acciones naturales sobre el libro de movimientos y devuelve la frase de efecto.
/// No duplica la lógica de escritura: delega en <see cref="IVacationMovementService"/>.
/// </summary>
public sealed class VacationActionService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationMovementService movements,
    IImpersonationWriteGuard writeGuard) : IVacationActionService
{
    public async Task<VacationActionEffectDto> RegistrarVencimientoAsync(
        VacationExpireActionInput input,
        CancellationToken cancellationToken = default)
    {
        EnsureActor(input.Actor);
        if (input.Days <= 0m) throw new InvalidOperationException("Los días vencidos deben ser mayores que cero.");
        if (string.IsNullOrWhiteSpace(input.Period)) throw new InvalidOperationException("Indica el periodo.");

        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        var referenceId = await NextVencimientoReferenceAsync(cancellationToken);
        var pair = await movements.RegistrarVencimientoAsync(new VacationExpirationInput(
            input.EmployeeId,
            input.Period,
            input.Period,
            input.Days,
            input.Date,
            referenceId,
            input.Motivo,
            input.Actor), cancellationToken);

        return new VacationActionEffectDto(
            VacationActionKind.Vencidos,
            $"Se moverán {input.Days:0.##} días de {input.Period} a vencidas.",
            pair.Destination.MovementId);
    }

    public async Task<VacationActionEffectDto> MarcarAcumuladosAsync(
        VacationAccumulateActionInput input,
        CancellationToken cancellationToken = default)
    {
        EnsureActor(input.Actor);
        if (input.Days <= 0m) throw new InvalidOperationException("Los días a acumular deben ser mayores que cero.");
        if (string.IsNullOrWhiteSpace(input.Period)) throw new InvalidOperationException("Indica el periodo.");

        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var vencida = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == input.EmployeeId
                               && movement.Type == VacationMovementType.Vencimiento
                               && movement.Bag == VacationMovementBag.LegalesVencidas
                               && movement.Days > 0m
                               && movement.Period == input.Period
                               && movement.State == VacationMovementState.Vigente)
            .OrderByDescending(movement => movement.Id)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException(
                $"No hay vencidas en {input.Period}; registra primero “Estos días vencieron”.");

        await movements.MarcarAcumuladaAsync(vencida.Id,
            new VacationAccumulatedInput(true, input.Motivo ?? "Acumulación confirmada", input.Actor),
            cancellationToken);

        return new VacationActionEffectDto(
            VacationActionKind.Acumulados,
            $"Se marcarán {input.Days:0.##} días de {input.Period} como acumulados; no cambia el saldo.",
            vencida.Id);
    }

    public async Task<VacationActionEffectDto> RegistrarCompraAsync(
        VacationPurchaseActionInput input,
        CancellationToken cancellationToken = default)
    {
        EnsureActor(input.Actor);
        if (input.Days <= 0m) throw new InvalidOperationException("Los días comprados deben ser mayores que cero.");
        if (string.IsNullOrWhiteSpace(input.Period)) throw new InvalidOperationException("Indica el periodo.");
        if (input.AcuerdoCompraId <= 0) throw new InvalidOperationException("La compra exige un acuerdo.");

        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        var movement = await movements.RegistrarCompensacionAsync(new VacationCompensationInput(
            input.EmployeeId,
            input.Days,
            VacationMovementBag.Legales,
            input.Date,
            input.Period,
            null,
            input.Motivo,
            input.Actor,
            input.AcuerdoCompraId), cancellationToken);

        return new VacationActionEffectDto(
            VacationActionKind.Compra,
            $"Se registrarán {input.Days:0.##} días comprados en {input.Period} con el acuerdo #{input.AcuerdoCompraId}.",
            movement.MovementId);
    }

    public async Task<VacationActionEffectDto> CorregirGanadasAsync(
        VacationEarnedCorrectionActionInput input,
        CancellationToken cancellationToken = default)
    {
        EnsureActor(input.Actor);
        if (string.IsNullOrWhiteSpace(input.Period)) throw new InvalidOperationException("Indica el periodo.");

        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var current = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == input.EmployeeId
                               && movement.Period == input.Period
                               && movement.Bag == VacationMovementBag.Legales
                               && movement.State == VacationMovementState.Vigente
                               && (movement.Type == VacationMovementType.Devengo
                                   || movement.Type == VacationMovementType.Ajuste)
                               && movement.ReferenceType != VacationMovementReference.Apertura)
            .SumAsync(movement => movement.Days, cancellationToken);

        var delta = input.NewTotal - current;
        if (delta == 0m)
        {
            return new VacationActionEffectDto(
                VacationActionKind.CorregirGanadas,
                $"Las ganadas de {input.Period} ya son {input.NewTotal:0.##}; no hay cambios.");
        }

        var movement = await movements.RegistrarAjusteGanadasAsync(new VacationGanadasAdjustmentInput(
            input.EmployeeId,
            input.Period,
            delta,
            input.Date,
            input.Motivo,
            input.Actor), cancellationToken);

        return new VacationActionEffectDto(
            VacationActionKind.CorregirGanadas,
            $"Las ganadas de {input.Period} pasarán de {current:0.##} a {input.NewTotal:0.##} días.",
            movement.MovementId);
    }

    private static void EnsureActor(string actor)
    {
        if (string.IsNullOrWhiteSpace(actor))
            throw new InvalidOperationException("La acción exige un autor.");
    }

    private async Task<int> NextVencimientoReferenceAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var max = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.ReferenceType == VacationMovementReference.Vencimiento
                               && movement.ReferenceId != null)
            .MaxAsync(movement => (int?)movement.ReferenceId, cancellationToken);

        return (max ?? 0) + 1;
    }
}
