using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Asignación de solicitud con su efecto contable real. Si el movimiento al que está vinculada fue
/// revertido (total o parcialmente), los días revertidos dejan de ser goce efectivo. Preserva la
/// fila histórica: no elimina asignaciones, solo calcula cuántos días siguen vigentes.
/// </summary>
public sealed record VacationEffectiveAssignmentRow(
    int AssignmentId,
    int EmployeeId,
    int VacationId,
    int MovementId,
    string Bag,
    string? Period,
    decimal Days,
    string? VinculoLaboralId,
    string? EarningPeriodId,
    bool IdentidadCompleta)
{
    public DateOnly MovementDate { get; init; }
}

/// <summary>
/// Fuente única del goce efectivo por asignación. El reverso se identifica por
/// <c>ReversalOfMovementId</c> sobre el movimiento original; un reverso total deja la asignación en
/// cero y uno parcial descuenta primero las asignaciones más antiguas del movimiento.
/// </summary>
/// <summary>
/// Goce efectivo agregado por vínculo y período, con su identidad y confiabilidad. Es la base
/// reutilizable para el futuro motor 7-8-15: no incluye reservas (se obtienen con
/// <see cref="VacationReservationBuilder"/>) ni duración original (se lee de la solicitud).
/// </summary>
public sealed record VacationEffectiveConsumptionRow(
    int EmployeeId,
    string? VinculoLaboralId,
    string? Period,
    decimal GoceEfectivo,
    int Solicitudes,
    decimal DiasAdelantados,
    bool IdentidadCompleta);

public static class VacationEffectiveAssignments
{
    private const decimal Tolerance = 0.00005m;

    public static async Task<IReadOnlyList<VacationEffectiveAssignmentRow>> LoadAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        CancellationToken cancellationToken = default,
        bool goceOnly = false)
    {
        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return [];

        var query = db.VacationRequestAssignments
            .AsNoTracking()
            .Where(assignment => ids.Contains(assignment.Movement.EmployeeId)
                                 && assignment.Movement.State == VacationMovementState.Vigente);
        if (goceOnly)
        {
            query = query.Where(assignment => assignment.Movement.Type == VacationMovementType.Goce);
        }

        var rows = await query
            .Select(assignment => new
            {
                assignment.Id,
                assignment.Movement.EmployeeId,
                assignment.VacationId,
                assignment.MovementId,
                assignment.Bag,
                assignment.Period,
                assignment.Days,
                assignment.VinculoLaboralId,
                assignment.EarningPeriodId,
                MovementDays = assignment.Movement.Days,
                MovementDate = assignment.Movement.Date,
            })
            .ToListAsync(cancellationToken);

        if (rows.Count == 0) return [];

        var movementIds = rows.Select(row => row.MovementId).Distinct().ToArray();
        var reversals = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.ReversalOfMovementId != null
                               && movement.State == VacationMovementState.Vigente
                               && movementIds.Contains(movement.ReversalOfMovementId.Value))
            .Select(movement => new
            {
                OriginalId = movement.ReversalOfMovementId!.Value,
                movement.Days,
            })
            .ToListAsync(cancellationToken);
        var reversedByMovement = reversals
            .GroupBy(reversal => reversal.OriginalId)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(reversal => Math.Abs(reversal.Days)));

        var result = new List<VacationEffectiveAssignmentRow>(rows.Count);
        foreach (var group in rows.GroupBy(row => row.MovementId))
        {
            var movementDays = Math.Abs(group.First().MovementDays);
            var reversed = Math.Min(reversedByMovement.GetValueOrDefault(group.Key), movementDays);

            // Movimiento totalmente revertido: no aporta días efectivos.
            if (movementDays - reversed <= Tolerance) continue;

            var remainingReversal = reversed;
            foreach (var row in group.OrderBy(item => item.Id))
            {
                var effective = row.Days;
                if (remainingReversal > 0m)
                {
                    var take = Math.Min(effective, remainingReversal);
                    effective -= take;
                    remainingReversal -= take;
                }

                if (effective <= Tolerance) continue;

                result.Add(new VacationEffectiveAssignmentRow(
                    row.Id,
                    row.EmployeeId,
                    row.VacationId,
                    row.MovementId,
                    row.Bag,
                    row.Period,
                    effective,
                    row.VinculoLaboralId,
                    row.EarningPeriodId,
                    IdentidadCompleta: !string.IsNullOrWhiteSpace(row.VinculoLaboralId)
                                        && !string.IsNullOrWhiteSpace(row.EarningPeriodId)
                                        && !string.IsNullOrWhiteSpace(row.Period))
                {
                    MovementDate = row.MovementDate
                });
            }
        }

        return result;
    }

    /// <summary>Agrupa el goce efectivo por vínculo y período.</summary>
    public static IReadOnlyList<VacationEffectiveConsumptionRow> Summarize(
        IEnumerable<VacationEffectiveAssignmentRow> rows) =>
        rows.GroupBy(row => (
                row.EmployeeId,
                Vinculo: string.IsNullOrWhiteSpace(row.VinculoLaboralId) ? null : row.VinculoLaboralId!.Trim(),
                Period: string.IsNullOrWhiteSpace(row.Period) ? null : row.Period!.Trim()))
            .Select(group => new VacationEffectiveConsumptionRow(
                group.Key.EmployeeId,
                group.Key.Vinculo,
                group.Key.Period,
                group.Where(row => !IsAdvance(row.Bag)).Sum(row => row.Days),
                group.Select(row => row.VacationId).Distinct().Count(),
                group.Where(row => IsAdvance(row.Bag)).Sum(row => row.Days),
                group.All(row => row.IdentidadCompleta)))
            .OrderBy(row => row.EmployeeId)
            .ThenBy(row => row.VinculoLaboralId)
            .ThenBy(row => row.Period)
            .ToList();

    private static bool IsAdvance(string? bag) =>
        string.Equals(bag, VacationMovementBag.Adelantada, StringComparison.OrdinalIgnoreCase)
        || string.Equals(bag, VacationMovementBag.Adelantadas, StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<VacationMovementAllocation> ToAllocations(
        this IEnumerable<VacationEffectiveAssignmentRow> rows) =>
        rows.Select(row => new VacationMovementAllocation(
                row.MovementId,
                row.Bag,
                row.Period,
                row.Days))
            .ToList();
}
