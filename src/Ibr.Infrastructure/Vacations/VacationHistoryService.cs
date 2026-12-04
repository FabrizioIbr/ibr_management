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

        var allocations = await db.VacationRequestAssignments
            .AsNoTracking()
            .Where(assignment => assignment.Movement.EmployeeId == employeeId
                                 && assignment.Movement.State == VacationMovementState.Vigente)
            .Select(assignment => new VacationMovementAllocation(
                assignment.MovementId,
                assignment.Bag,
                assignment.Period,
                assignment.Days))
            .ToListAsync(cancellationToken);

        await EnsureRequestsAreAssignedAsync(db, employeeId, movements, allocations, cancellationToken);

        var currentRows = await db.LedgerFinales
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .ToListAsync(cancellationToken);

        var asOf = clock.PeruToday();
        var enrichedEntries = VacationOpeningClassificationEvidence.EnrichEntries(movements, currentRows, asOf);
        var enrichedAllocations = VacationOpeningClassificationEvidence.EnrichAllocations(
            allocations, movements, currentRows, asOf);
        var projection = VacationLedgerProjector.Build(enrichedEntries, enrichedAllocations);
        if (projection.Count == 0)
            throw new InvalidOperationException("Los movimientos no generan filas de Histórico para superponer.");

        if (projection.Any(row => string.IsNullOrWhiteSpace(row.Period)))
            throw new InvalidOperationException("Hay movimientos sin periodo; corrige el periodo antes de superponer.");

        EnsureProjectionHasSense(projection);

        var byKey = currentRows.ToDictionary(
            row => (row.Period, row.BagType),
            row => row);

        var now = clock.UtcStamp();
        var created = 0;
        var updated = 0;

        foreach (var projected in projection)
        {
            if (!byKey.TryGetValue((projected.Period, projected.BagType), out var row))
            {
                row = new VacationLedgerFinal
                {
                    EmployeeId = employeeId,
                    Period = projected.Period,
                    BagType = projected.BagType,
                    IsCurrent = true,
                    CalculatedAt = now,
                };
                db.LedgerFinales.Add(row);
                byKey[(projected.Period, projected.BagType)] = row;
                created++;
            }
            else
            {
                updated++;
            }

            row.EarnedDays = projected.Ganadas;
            row.TakenDays = projected.Tomadas;
            row.CompensatedDays = projected.Compensadas;
            row.AdvancedDays = projected.Adelantadas;
            row.ExpiredDays = projected.Vencidas;
            row.TruncatedDays = projected.BagType == VacationLedgerCategory.Legales ? row.TruncatedDays : 0m;
            row.AccumulatedDays = projected.Acumuladas;
            row.PendingBalance = projected.Saldo;
            row.IsCurrent = true;
            row.CalculatedAt = now;

            if (projected.BagType != VacationLedgerCategory.LegalesAcumuladas)
            {
                VacationLedgerBalance.Recalculate(row);
                row.PendingBalance = projected.Saldo + row.TruncatedDays;
            }
        }

        var projectedKeys = projection
            .Select(row => (row.Period, row.BagType))
            .ToHashSet();

        var retired = 0;
        foreach (var row in currentRows)
        {
            if (projectedKeys.Contains((row.Period, row.BagType))) continue;
            if (VacationLedgerProjector.IsEmpty(row)) continue;
            row.IsCurrent = false;
            row.CalculatedAt = now;
            retired++;
        }

        await db.SaveChangesAsync(cancellationToken);

        var saldo = byKey.Values.Where(row => row.IsCurrent).Sum(row => row.PendingBalance);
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
        IReadOnlyList<VacationMovement> movements,
        IReadOnlyList<VacationMovementAllocation> allocations,
        CancellationToken cancellationToken)
    {
        var approved = await db.VacationRequests
            .AsNoTracking()
            .Where(request => request.EmployeeId == employeeId
                              && request.Status == "approved"
                              && request.EstadoMapeo != VacationRequestMapeoEstado.Corte
                              && request.EstadoMapeo != VacationRequestMapeoEstado.MapeadaTemp
                              && request.RequiereAuditoria != true)
            .Select(request => request.VacationId)
            .ToListAsync(cancellationToken);

        var goceIds = movements
            .Where(movement => (movement.Type == VacationMovementType.Goce || movement.Type == VacationMovementType.Tomadas)
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId is not null)
            .Select(movement => movement.ReferenceId!.Value)
            .ToHashSet();

        var pending = approved.Where(vacationId => !goceIds.Contains(vacationId)).ToList();
        if (pending.Count > 0)
        {
            var sample = string.Join(", ", pending.Take(3).Select(id => $"#{id}"));
            throw new InvalidOperationException(
                $"Hay {pending.Count} solicitud(es) aprobada(s) sin Goce ({sample}). " +
                "Asigna todas las solicitudes antes de superponer.");
        }

        var allocationsByMovement = allocations
            .GroupBy(allocation => allocation.MovementId)
            .ToDictionary(group => group.Key, group => group.ToList());

        foreach (var goce in movements.Where(movement => (movement.Type == VacationMovementType.Goce || movement.Type == VacationMovementType.Tomadas)))
        {
            var own = allocationsByMovement.GetValueOrDefault(goce.Id, []);
            if (own.Count == 0)
            {
                if (goce.Bag is null)
                    throw new InvalidOperationException(
                        $"El Goce #{goce.Id} no tiene bolsa ni asignaciones; no se puede repartir.");
                continue;
            }

            var assigned = own.Sum(allocation => allocation.Days);
            var movementDays = Math.Abs(goce.Days);
            if (Math.Abs(assigned - movementDays) > 0.01m)
                throw new InvalidOperationException(
                    $"El Goce #{goce.Id} tiene {movementDays:0.##} días y sus asignaciones suman " +
                    $"{assigned:0.##}. Corrige la asignación antes de superponer.");
        }
    }

    private static void EnsureProjectionHasSense(IReadOnlyList<VacationLedgerProjectionRow> projection)
    {
        foreach (var row in projection.Where(row => row.BagType == VacationLedgerCategory.Legales))
        {
            var consumed = row.Tomadas - row.Adelantadas + row.Compensadas + row.Vencidas;
            if (consumed > row.Ganadas + 0.01m)
                throw new InvalidOperationException(
                    $"El periodo {row.Period} consume {consumed:0.##} días y solo tiene " +
                    $"{row.Ganadas:0.##} ganados. Corrige los movimientos antes de superponer.");
        }

        foreach (var row in projection.Where(row => row.BagType == VacationLedgerCategory.LegalesVencidas))
        {
            var consumed = row.Tomadas - row.Adelantadas + row.Compensadas;
            if (consumed > row.Ganadas + row.Acumuladas + 0.01m)
                throw new InvalidOperationException(
                    $"Las vencidas del periodo {row.Period} consumen {consumed:0.##} días y solo tienen " +
                    $"{row.Ganadas + row.Acumuladas:0.##}. Corrige los movimientos antes de superponer.");
        }
    }
}



