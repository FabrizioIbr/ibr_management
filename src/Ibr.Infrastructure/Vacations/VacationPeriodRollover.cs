using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Cierre automático de periodos por aniversario de ingreso (Opción A).
/// Al cerrar:
///   * las Truncas del periodo se convierten en Ganadas Legales;
///   * los Goces con bolsa Truncas/Adelantada pasan a Legales (Tomadas);
///   * las asignaciones de esos Goces también pasan a Legales;
///   * el saldo se mantiene y se crea la fila del periodo nuevo.
/// No usa el año calendario: cada colaborador avanza con su fecha de ingreso.
/// </summary>
internal static class VacationPeriodRollover
{
    private const string ConversionReason = "Cierre por aniversario";
    private const string SystemActor = "Sistema";

    public static async Task<int> ApplyAsync(
        IbrDbContext db,
        int employeeId,
        DateOnly today,
        DateTime now,
        CancellationToken cancellationToken = default)
    {
        var employee = await db.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == employeeId, cancellationToken);
        if (employee is null) return 0;

        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => period.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);

        var anchor = VacationPeriodResolver.ResolveAnchor(employee.HireDate, employeePeriods);
        if (anchor is null) return 0;

        var periods = VacationPeriodResolver.Generate(anchor.Value, today, extraFuture: 0);
        var current = periods.LastOrDefault();
        if (current is null) return 0;

        var persistedRows = await db.LedgerFinales
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .ToListAsync(cancellationToken);

        // Incluye las filas agregadas en esta misma pasada (por ejemplo las truncas de ApiBuk)
        // que todavía no se guardaron: así no se duplica el periodo recién creado.
        var currentRows = new List<VacationLedgerFinal>(persistedRows);
        foreach (var entry in db.ChangeTracker.Entries<VacationLedgerFinal>())
        {
            if (entry.State == EntityState.Added
                && entry.Entity.EmployeeId == employeeId
                && entry.Entity.IsCurrent
                && !currentRows.Contains(entry.Entity))
            {
                currentRows.Add(entry.Entity);
            }
        }

        var ledger = currentRows
            .Where(row => row.BagType == VacationLedgerCategory.Legales)
            .ToList();

        var movements = await db.VacationMovements
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);

        var changed = 0;

        foreach (var period in periods.Where(item => item.Index < current.Index))
        {
            var row = ledger.FirstOrDefault(item => item.Period == period.Label);
            if (row is null) continue;

            var truncasMovements = movements
                .Where(movement => movement.Bag == VacationMovementBag.Truncas
                                   && movement.Period == period.Label
                                   && movement.Days > 0m
                                   && movement.State == VacationMovementState.Vigente)
                .OrderByDescending(movement => movement.Id)
                .ToList();

            if (row.TruncatedDays > 0m || truncasMovements.Count > 0)
            {
                var truncas = truncasMovements.Count > 0
                    ? truncasMovements.Sum(movement => movement.Days)
                    : row.TruncatedDays;

                if (truncasMovements.Count == 0)
                {
                    var conversion = new VacationMovement
                    {
                        EmployeeId = employeeId,
                        Type = VacationMovementType.Devengo,
                        Bag = VacationMovementBag.Legales,
                        Period = period.Label,
                        Date = period.End,
                        Days = truncas,
                        ReferenceType = VacationMovementReference.Cierre,
                        ReferenceId = null,
                        Reason = ConversionReason,
                        State = VacationMovementState.Vigente,
                        CreatedBy = SystemActor,
                        CreatedAt = now,
                    };
                    db.VacationMovements.Add(conversion);
                    movements.Add(conversion);
                }
                else
                {
                    var primary = truncasMovements[0];
                    primary.Type = VacationMovementType.Devengo;
                    primary.Bag = VacationMovementBag.Legales;
                    primary.Days = truncas;
                    primary.Date = period.End;
                    primary.Reason = ConversionReason;

                    foreach (var extra in truncasMovements.Skip(1))
                    {
                        Annul(extra, now, "Truncas consolidadas en Ganadas del periodo");
                    }
                }

                row.EarnedDays += truncas;
                row.TruncatedDays = 0m;
            }

            var goceIds = movements
                .Where(movement => movement.Type == VacationMovementType.Goce
                                   && movement.Period == period.Label
                                   && movement.State == VacationMovementState.Vigente)
                .Select(movement => movement.Id)
                .ToList();

            if (goceIds.Count > 0)
            {
                foreach (var goce in movements.Where(movement =>
                             goceIds.Contains(movement.Id)
                             && (movement.Bag == VacationMovementBag.Truncas
                                 || movement.Bag == VacationMovementBag.Adelantada)))
                {
                    goce.Bag = VacationMovementBag.Legales;
                }

                var assignments = await db.VacationRequestAssignments
                    .Where(assignment => goceIds.Contains(assignment.MovementId)
                                         && (assignment.Bag == VacationMovementBag.Truncas
                                             || assignment.Bag == VacationMovementBag.Adelantada))
                    .ToListAsync(cancellationToken);

                foreach (var assignment in assignments)
                {
                    assignment.Bag = VacationMovementBag.Legales;
                }
            }

            row.AdvancedDays = 0m;
            VacationLedgerBalance.Recalculate(row);
            row.CalculatedAt = now;
            changed++;
        }

        // Periodo nuevo (ingreso o aniversario): se crean las DOS filas estructurales del periodo,
        // Legales y Legales_Vencidas, para que ApiBuk pueda escribir las truncas automáticamente.
        // Si el periodo ya existía en la BD, el Excel manda: no se añaden bolsas que no trae.
        var periodExisted = persistedRows.Any(row => row.Period == current.Label);
        if (!periodExisted)
        {
            if (currentRows.All(row => row.Period != current.Label
                                       || row.BagType != VacationLedgerCategory.Legales))
            {
                var legales = new VacationLedgerFinal
                {
                    EmployeeId = employeeId,
                    Period = current.Label,
                    PeriodStartDate = current.Start,
                    PeriodEndDate = current.End,
                    MaxUseDate = current.End.AddYears(1),
                    BagType = VacationLedgerCategory.Legales,
                    IsCurrent = true,
                    CalculatedAt = now,
                };
                db.LedgerFinales.Add(legales);
                currentRows.Add(legales);
                ledger.Add(legales);
                changed++;
            }

            if (currentRows.All(row => row.Period != current.Label
                                       || row.BagType != VacationLedgerCategory.LegalesVencidas))
            {
                var vencidas = new VacationLedgerFinal
                {
                    EmployeeId = employeeId,
                    Period = current.Label,
                    PeriodStartDate = current.Start,
                    PeriodEndDate = current.End,
                    MaxUseDate = current.End.AddYears(1),
                    BagType = VacationLedgerCategory.LegalesVencidas,
                    IsCurrent = true,
                    CalculatedAt = now,
                };
                db.LedgerFinales.Add(vencidas);
                currentRows.Add(vencidas);
                changed++;
            }
        }

        return changed;
    }

    private static void Annul(VacationMovement movement, DateTime now, string reason)
    {
        movement.State = VacationMovementState.Anulado;
        movement.VoidedBy = SystemActor;
        movement.VoidedAt = now;
        movement.VoidReason = reason;
    }
}
