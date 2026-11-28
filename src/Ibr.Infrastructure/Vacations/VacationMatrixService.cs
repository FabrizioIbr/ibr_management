using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Matriz de saldos calculada desde el libro de movimientos. Solo lectura: no escribe ni llama al
/// guard. La columna Tomadas se contrasta contra <c>Solicitud_Asignaciones</c> para saber si cuadra.
/// </summary>
public sealed class VacationMatrixService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationFifoProposalService proposalService,
    TimeProvider clock) : IVacationMatrixService
{
    public async Task<VacationMatrixDto> GetMatrixAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var employee = await db.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == employeeId
                                         && item.CompanyId == 2
                                         && item.Status == "activo", cancellationToken)
            ?? throw new InvalidOperationException($"El empleado {employeeId} no existe o no está activo.");

        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => period.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);

        var asOf = clock.PeruToday();
        var anchor = VacationPeriodResolver.ResolveAnchor(employee.HireDate, employeePeriods);
        var periods = anchor is { } start
            ? VacationPeriodResolver.Generate(start, asOf, extraFuture: 0).Select(period => period.Label).ToList()
            : [];

        var movements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);

        var assignments = await db.VacationRequestAssignments
            .AsNoTracking()
            .Where(assignment => assignment.Movement.EmployeeId == employeeId
                                 && assignment.Movement.State == VacationMovementState.Vigente
                                 && assignment.Movement.Type == VacationMovementType.Goce)
            .Select(assignment => new { assignment.Period, assignment.Bag, assignment.Days })
            .ToListAsync(cancellationToken);

        var assigned = assignments
            .GroupBy(item => (item.Period, item.Bag))
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Days));

        var cutoff = movements
            .Where(movement => string.Equals(movement.ReferenceType, VacationMovementReference.Apertura,
                StringComparison.OrdinalIgnoreCase))
            .Select(movement => (DateOnly?)movement.Date)
            .Max();

        var cells = new Dictionary<(string? Period, string Bag, bool EsAcumulada), Cell>();

        foreach (var movement in movements.Where(movement => movement.Bag is not null))
        {
            var isOpening = string.Equals(movement.ReferenceType, VacationMovementReference.Apertura,
                StringComparison.OrdinalIgnoreCase);
            var esAcumulada = movement.Bag == VacationMovementBag.LegalesVencidas && movement.EsAcumulada;
            var key = (movement.Period, movement.Bag!, esAcumulada);

            if (!cells.TryGetValue(key, out var cell))
            {
                cell = new Cell();
                cells[key] = cell;
            }

            if (isOpening) cell.Apertura += movement.Days;
            if (movement.Type == VacationMovementType.Devengo) cell.Ganadas += movement.Days;
            if (movement.Type == VacationMovementType.Ajuste && !isOpening) cell.Ganadas += movement.Days;
            if (movement.Type == VacationMovementType.Goce && movement.Days < 0m) cell.Tomadas += -movement.Days;
            if (movement.Type == VacationMovementType.Compensacion && movement.Days < 0m) cell.Compensadas += -movement.Days;
            if (movement.Type == VacationMovementType.Vencimiento && movement.Days < 0m) cell.Vencidas += -movement.Days;
            if (movement.Type == VacationMovementType.Vencimiento && movement.Days > 0m && movement.EsAcumulada)
                cell.Acumuladas += movement.Days;
            if (movement.Bag == VacationMovementBag.Truncas) cell.Truncas += movement.Days;
            if (movement.Bag == VacationMovementBag.Adelantada) cell.Adelantadas += movement.Days < 0m ? -movement.Days : 0m;

            cell.Saldo += movement.Days;
        }

        var rows = new List<VacationMatrixRowDto>(cells.Count);
        foreach (var (key, cell) in cells)
        {
            var asignado = assigned.GetValueOrDefault((key.Period, key.Bag));
            var diferencia = cell.Tomadas - asignado;
            var consumido = cell.Tomadas + cell.Compensadas + cell.Vencidas;
            var baseDisponible = cell.Ganadas + cell.Apertura;
            // La bolsa Adelantada es una clasificación del consumo actual, no un exceso:
            // su saldo negativo se cubre con las Truncas del periodo y no debe pintarse en rojo.
            var excede = key.Bag != VacationMovementBag.Adelantada && consumido > baseDisponible;
            var motivo = excede
                ? $"Tomadas + Compensadas + Vencidas ({consumido:0.##}) supera Ganadas + Apertura ({baseDisponible:0.##}) por {consumido - baseDisponible:0.##}."
                : null;

            rows.Add(new VacationMatrixRowDto(
                key.Period,
                key.Bag,
                key.EsAcumulada,
                cell.Apertura,
                cell.Ganadas,
                cell.Tomadas,
                cell.Compensadas,
                cell.Adelantadas,
                cell.Vencidas,
                cell.Acumuladas,
                cell.Truncas,
                cell.Saldo,
                asignado,
                diferencia,
                diferencia == 0m,
                excede,
                motivo));
        }

        rows = rows
            .OrderByDescending(row => row.Period)
            .ThenBy(row => row.Bag)
            .ThenBy(row => row.EsAcumulada)
            .ToList();

        var quality = await BuildQualityAsync(employeeId, cancellationToken);

        return new VacationMatrixDto(
            employeeId,
            employee.FullName,
            employee.DocumentNumber,
            asOf,
            cutoff,
            rows,
            rows.Sum(row => row.Saldo),
            rows.Where(row => row.Diferencia > 0m).Sum(row => row.Diferencia),
            quality,
            periods);
    }

    private async Task<IReadOnlyList<VacationMatrixQualityCaseDto>> BuildQualityAsync(
        int employeeId,
        CancellationToken cancellationToken)
    {
        var proposal = await proposalService.ProposeAsync(employeeId, cancellationToken);
        return proposal.Casos
            .Where(item => item.Kind is VacationProposalCaseKind.Solapada or VacationProposalCaseKind.DiasInconsistentes)
            .Select(item => new VacationMatrixQualityCaseDto(item.VacationId, item.Kind, item.Detail, item.Days))
            .ToList();
    }

    private sealed class Cell
    {
        public decimal Apertura { get; set; }
        public decimal Ganadas { get; set; }
        public decimal Tomadas { get; set; }
        public decimal Compensadas { get; set; }
        public decimal Adelantadas { get; set; }
        public decimal Vencidas { get; set; }
        public decimal Acumuladas { get; set; }
        public decimal Truncas { get; set; }
        public decimal Saldo { get; set; }
    }
}

