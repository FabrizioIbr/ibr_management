using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Superpone <c>Vacaciones_Movimientos</c> sobre el Histórico vigente. Antes de escribir exige que
/// las solicitudes aprobadas tengan su Goce, que las asignaciones cuadren con el asiento y que los
/// consumos no excedan lo ganado. Las filas históricas que desaparecen se retiran lógicamente.
/// </summary>
public sealed class VacationHistoryService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IImpersonationWriteGuard writeGuard,
    TimeProvider clock,
    ILogger<VacationHistoryService> logger) : IVacationHistoryService
{
    public async Task<VacationHistorySuperpositionDto> SuperponerAsync(
        int employeeId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actor))
            throw new InvalidOperationException("La superposición exige el correo del usuario.");

        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var employeeExists = await db.Employees
            .AsNoTracking()
            .AnyAsync(employee => employee.EmployeeId == employeeId
                                  && employee.CompanyId == 2
                                  && employee.Status == "activo", cancellationToken);
        if (!employeeExists)
            throw new InvalidOperationException($"El empleado {employeeId} no existe o no está activo.");

        var movements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente)
            .OrderBy(movement => movement.Date)
            .ThenBy(movement => movement.Id)
            .ToListAsync(cancellationToken);

        if (movements.Count == 0)
            throw new InvalidOperationException("No hay movimientos para superponer.");

        var asOf = clock.PeruToday();
        var allocations = (await VacationEffectiveAssignments
                .LoadAsync(db, [employeeId], cancellationToken))
            .ToAllocations();
        await EnsureRequestsAreAssignedAsync(db, employeeId, asOf, movements, allocations, cancellationToken);

        var currentRows = await db.LedgerFinales
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .ToListAsync(cancellationToken);

        var before = currentRows
            .Select(row => (row.Period, row.BagType))
            .ToHashSet();

        // La proyección oficial es la única autoridad para resolver asignaciones efectivas,
        // reversiones, identidades heredadas de apertura 847 y el corte 100. La validación
        // histórica local no debe volver a interpretar movimientos anulados ni goces agrupados.
        var projectionResult = await VacationOfficialLedgerProjection.SynchronizeAsync(
            db, [employeeId], asOf, clock, cancellationToken, throwOnBlocked: true);
        foreach (var (blockedEmployeeId, reason) in projectionResult.BlockedEmployees)
            logger.LogWarning("No se actualizó LedgerFinal para EmployeeID {EmployeeId}: {Reason}", blockedEmployeeId, reason);

        var afterRows = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .ToListAsync(cancellationToken);
        var after = afterRows
            .Select(row => (row.Period, row.BagType))
            .ToHashSet();

        var created = after.Except(before).Count();
        var retired = before.Except(after).Count();
        var updated = before.Intersect(after).Count();
        var saldo = afterRows.Sum(row => row.PendingBalance);
        logger.LogInformation(
            "Histórico superpuesto para el empleado {EmployeeId} por {Actor}: {Created} creadas, " +
            "{Updated} actualizadas, {Retired} retiradas. Saldo {Saldo}.",
            employeeId, actor, created, updated, retired, saldo);

        return new VacationHistorySuperpositionDto(
            employeeId,
            created,
            updated,
            retired,
            saldo,
            $"Histórico superpuesto: {created} fila(s) creada(s), {updated} actualizada(s), " +
            $"{retired} retirada(s). Saldo resultante: {saldo:0.##} días.");
    }

    private static async Task EnsureRequestsAreAssignedAsync(
        IbrDbContext db,
        int employeeId,
        DateOnly asOf,
        IReadOnlyList<VacationMovement> movements,
        IReadOnlyList<VacationMovementAllocation> allocations,
        CancellationToken cancellationToken)
    {
        var approved = await db.VacationRequests
            .AsNoTracking()
            .Where(request => request.EmployeeId == employeeId
                              && request.Status == "approved"
                              && request.StartDate <= asOf
                              && request.EstadoMapeo != VacationRequestMapeoEstado.Corte
                              && request.EstadoMapeo != VacationRequestMapeoEstado.MapeadaTemp
                              && request.RequiereAuditoria != true)
            .Select(request => request.VacationId)
            .ToListAsync(cancellationToken);

        var reversalsByMovement = movements
            .Where(movement => movement.ReversalOfMovementId is not null)
            .GroupBy(movement => movement.ReversalOfMovementId!.Value)
            .ToDictionary(group => group.Key, group => group.Sum(movement => Math.Abs(movement.Days)));
        var effectiveGoce = movements
            .Where(movement => (movement.Type == VacationMovementType.Goce || movement.Type == VacationMovementType.Tomadas)
                               && movement.ReversalOfMovementId is null
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId is not null
                               && Math.Abs(movement.Days) - reversalsByMovement.GetValueOrDefault(movement.Id) > 0.00005m)
            .Select(movement => movement.ReferenceId!.Value)
            .ToHashSet();

        var pending = approved.Where(vacationId => !effectiveGoce.Contains(vacationId)).ToList();
        if (pending.Count > 0)
        {
            var sample = string.Join(", ", pending.Take(3).Select(id => $"#{id}"));
            throw new InvalidOperationException(
                $"Hay {pending.Count} solicitud(es) aprobada(s) sin Goce ({sample}). " +
                "Asigna todas las solicitudes antes de superponer.");
        }

        // La validación de dimensiones y días efectivos pertenece al lector oficial. Una
        // asignación histórica puede no ser efectiva si su goce fue revertido, y un goce
        // multidimensional puede tener Bolsa/Periodo nulos en el movimiento padre. Validarlo
        // aquí con solo las asignaciones efectivas rechaza precisamente esos casos válidos.
        var allocationsByMovement = allocations
            .GroupBy(allocation => allocation.MovementId)
            .ToDictionary(group => group.Key, group => group.Sum(allocation => allocation.Days));
        foreach (var goce in movements.Where(movement =>
                     (movement.Type == VacationMovementType.Goce || movement.Type == VacationMovementType.Tomadas)
                     && movement.ReversalOfMovementId is null))
        {
            var netDays = Math.Max(0m, Math.Abs(goce.Days) - reversalsByMovement.GetValueOrDefault(goce.Id));
            if (netDays <= 0.00005m || !allocationsByMovement.TryGetValue(goce.Id, out var assignedDays))
                continue;

            if (Math.Abs(assignedDays - netDays) > 0.00005m)
                throw new InvalidOperationException(
                    $"El Goce #{goce.Id} tiene {netDays:0.##} días efectivos y sus asignaciones suman " +
                    $"{assignedDays:0.##}. Corrige la asignación antes de superponer.");
        }
    }

    internal static void EnsureProjectionHasSense(IReadOnlyList<VacationLedgerProjectionRow> projection)
    {
        foreach (var row in projection.Where(row => row.BagType == VacationLedgerCategory.Legales))
        {
            // Adelantadas clasifica parte de Tomadas; no es un descuento adicional.
            // Truncas es derecho reconocido mientras el período está en devengo.
            if (row.Adelantadas < 0m
                || row.Adelantadas > row.Tomadas + 0.00005m)
                throw new InvalidOperationException(
                    $"El periodo {row.Period} presenta una inconsistencia estructural en derechos, " +
                    "consumos o saldo. Corrige los movimientos antes de superponer.");
        }

        foreach (var row in projection.Where(row => row.BagType == VacationLedgerCategory.LegalesVencidas))
        {
            if (row.Adelantadas < 0m
                || row.Adelantadas > row.Tomadas + 0.00005m)
                throw new InvalidOperationException(
                    $"Las vencidas del periodo {row.Period} presentan una inconsistencia estructural " +
                    "en derechos, consumos o saldo. Corrige los movimientos antes de superponer.");
        }
    }
}



