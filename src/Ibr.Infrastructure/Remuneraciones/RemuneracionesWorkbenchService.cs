using Ibr.Application.Auth;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Remuneraciones;

/// <summary>
/// Mesa de trabajo de Remuneraciones. Lee el ledger final y la conciliación ya calculados y
/// permite tres acciones puntuales: editar una celda con bitácora, sincronizar un colaborador
/// contra Buk y borrar su auditoría. No altera el consolidador de C4 ni el esquema.
/// </summary>
public sealed class RemuneracionesWorkbenchService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IImpersonationWriteGuard writeGuard,
    TimeProvider clock,
    ILogger<RemuneracionesWorkbenchService> logger) : IRemuneracionesWorkbenchService
{
    private const decimal MaxDias = 99_999_999.99m;

    public async Task<IReadOnlyList<EmpleadoWorkbenchDto>> SearchEmployeesAsync(
        string term,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Employees.AsNoTracking().Where(employee => employee.CompanyId == 2);

        if (!string.IsNullOrWhiteSpace(term))
        {
            var parts = term.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            query = parts.Aggregate(query, (current, part) =>
                current.Where(employee =>
                    EF.Functions.Like(employee.FullName, $"%{part}%") ||
                    (employee.DocumentNumber != null && EF.Functions.Like(employee.DocumentNumber, $"%{part}%"))));
        }

        var employees = await query
            .OrderBy(employee => employee.FullName)
            .Take(25)
            .Select(employee => new
            {
                employee.EmployeeId,
                employee.DocumentNumber,
                employee.FullName,
                employee.Status
            })
            .ToListAsync(cancellationToken);

        if (employees.Count == 0) return [];

        return employees
            .Select(employee => new EmpleadoWorkbenchDto(
                employee.EmployeeId,
                employee.DocumentNumber,
                employee.FullName,
                0,
                employee.Status))
            .ToList();
    }

    public async Task<IReadOnlyList<PeriodoWorkbenchDto>> GetPeriodosAsync(
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var periods = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.IsCurrent && row.Employee.CompanyId == 2 && row.Period != null && row.Period != "")
            .Select(row => row.Period)
            .Distinct()
            .ToListAsync(cancellationToken);

        return periods
            .OrderByDescending(period => period, StringComparer.OrdinalIgnoreCase)
            .Select(period => new PeriodoWorkbenchDto(period))
            .ToList();
    }

    public async Task<EmpleadoWorkbenchDetalleDto?> GetEmpleadoDetalleAsync(
        int employeeId,
        string? period,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employee = await FindEmployeeAsync(db, employeeId, cancellationToken);
        if (employee is null) return null;

        var ledgerQuery = db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent);

        if (!string.IsNullOrWhiteSpace(period))
        {
            ledgerQuery = ledgerQuery.Where(row => row.Period == period);
        }

        var periodsWithConvenio = (await db.ConveniosAcumulacion.AsNoTracking()
                .Where(item => item.EmployeeId == employeeId && item.Estado != "Anulado")
                .Select(item => item.PeriodoAcumulado)
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var periodsWithCompra = (await db.AcuerdosCompra.AsNoTracking()
                .Where(item => item.EmployeeId == employeeId && item.Estado != "Anulado")
                .Select(item => item.PeriodoComprado)
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var ledgerRows = await ledgerQuery
            .OrderBy(row => row.PeriodStartDate ?? DateOnly.MaxValue)
            .ThenBy(row => row.Period)
            .ThenBy(row => row.BagType)
            .ToListAsync(cancellationToken);

        var ledger = ledgerRows
            .Select(row => new LedgerRowDto(
                row.Id,
                row.EmployeeId,
                row.Period,
                row.BagType,
                row.PeriodStartDate,
                row.PeriodEndDate,
                row.MaxUseDate,
                row.EarnedDays,
                row.TakenDays,
                row.CompensatedDays,
                row.AdvancedDays,
                row.ExpiredDays,
                row.TruncatedDays,
                row.AccumulatedDays,
                row.PendingBalance,
                periodsWithConvenio.Contains(row.Period),
                periodsWithCompra.Contains(row.Period)))
            .ToList();

        var requests = await db.VacationRequests.AsNoTracking()
            .Where(request => request.EmployeeId == employeeId)
            .OrderByDescending(request => request.StartDate)
            .Select(request => new SolicitudWorkbenchDto(
                request.VacationId,
                request.StartDate,
                request.EndDate,
                request.Status,
                request.WorkingDays,
                request.CalendarDays,
                request.RequestedAt))
            .ToListAsync(cancellationToken);

        return new EmpleadoWorkbenchDetalleDto(employee, period, ledger, requests);
    }

    public async Task<IReadOnlyList<LedgerEmpleadoRowDto>> GetLedgerAsync(
        string? period,
        string? search,
        int limit = 1000,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var query = db.LedgerFinales.AsNoTracking()
            .Where(row => row.IsCurrent && row.Employee.CompanyId == 2);

        if (!string.IsNullOrWhiteSpace(period))
        {
            query = query.Where(row => row.Period == period);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var parts = search.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            query = parts.Aggregate(query, (current, part) =>
                current.Where(row =>
                    EF.Functions.Like(row.Employee.FullName, $"%{part}%") ||
                    (row.Employee.DocumentNumber != null && EF.Functions.Like(row.Employee.DocumentNumber, $"%{part}%"))));
        }

        var take = Math.Clamp(limit, 1, 2000);

        return await query
            .OrderBy(row => row.Employee.FullName)
            .ThenByDescending(row => row.Period)
            .ThenBy(row => row.BagType)
            .Take(take)
            .Select(row => new LedgerEmpleadoRowDto(
                row.Id,
                row.EmployeeId,
                row.Employee.DocumentNumber,
                row.Employee.FullName,
                row.Period,
                row.BagType,
                row.PeriodStartDate,
                row.PeriodEndDate,
                row.MaxUseDate,
                row.EarnedDays,
                row.TakenDays,
                row.CompensatedDays,
                row.AdvancedDays,
                row.ExpiredDays,
                row.TruncatedDays,
                row.AccumulatedDays,
                row.PendingBalance))
            .ToListAsync(cancellationToken);
    }


    public async Task<LedgerCellUpdateResultDto> UpdateLedgerCellAsync(
        int ledgerId,
        LedgerCellUpdateRequest request,
        CancellationToken cancellationToken = default,
        int? performedByUserId = null)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.LedgerFinales.FirstOrDefaultAsync(
                item => item.Id == ledgerId && item.IsCurrent, cancellationToken)
            ?? throw new InvalidOperationException(
                "La fila vigente del ledger ya no existe. Actualiza el panel e inténtalo de nuevo.");

        var governedByMovements = await db.VacationMovements
            .AsNoTracking()
            .AnyAsync(item => item.EmployeeId == row.EmployeeId
                              && item.State == VacationMovementState.Vigente
                              && item.Period == row.Period,
                cancellationToken);
        if (governedByMovements)
        {
            throw new InvalidOperationException(
                "La fila está gobernada por Vacaciones_Movimientos. Corrige el asiento contable; " +
                "el Ledger se recalcula desde el libro y no admite edición manual directa.");
        }

        if (request.Valor < 0m)
        {
            throw new InvalidOperationException("Los días no pueden ser negativos.");
        }

        if (request.Valor > MaxDias)
        {
            throw new InvalidOperationException($"Los días no pueden superar {MaxDias:N2}.");
        }

        var field = request.Campo.Trim();

        if (field == LedgerCampos.Acumuladas
            && await db.ConveniosAcumulacion.AsNoTracking().AnyAsync(
                item => item.EmployeeId == row.EmployeeId
                        && item.PeriodoAcumulado == row.Period
                        && item.Estado != "Anulado",
                cancellationToken))
        {
            throw new InvalidOperationException(
                "Este valor está gestionado en la pestaña 'Gestión Local'. Edita o elimina el convenio para cambiarlo.");
        }

        if (field == LedgerCampos.Compensadas
            && await db.AcuerdosCompra.AsNoTracking().AnyAsync(
                item => item.EmployeeId == row.EmployeeId
                        && item.PeriodoComprado == row.Period
                        && item.Estado != "Anulado",
                cancellationToken))
        {
            throw new InvalidOperationException(
                "Este valor está gestionado en la pestaña 'Gestión Local'. Edita o elimina la compra para cambiarlo.");
        }

        decimal previous;
        switch (field)
        {
            case LedgerCampos.Ganadas:
                previous = row.EarnedDays;
                row.EarnedDays = request.Valor;
                break;
            case LedgerCampos.Tomadas:
                previous = row.TakenDays;
                row.TakenDays = request.Valor;
                break;
            case LedgerCampos.Compensadas:
                previous = row.CompensatedDays;
                row.CompensatedDays = request.Valor;
                break;
            case LedgerCampos.Adelantadas:
                previous = row.AdvancedDays;
                row.AdvancedDays = request.Valor;
                break;
            case LedgerCampos.Vencidas:
                previous = row.ExpiredDays;
                row.ExpiredDays = request.Valor;
                break;
            case LedgerCampos.Truncas:
                previous = row.TruncatedDays;
                row.TruncatedDays = request.Valor;
                break;
            case LedgerCampos.Acumuladas:
                previous = row.AccumulatedDays;
                row.AccumulatedDays = request.Valor;
                break;
            case LedgerCampos.Saldo:
                previous = row.PendingBalance;
                row.PendingBalance = request.Valor;
                break;
            default:
                throw new InvalidOperationException($"El campo «{request.Campo}» no es editable en el ledger.");
        }

        // Recálculo obligatorio del Saldo (fila Legales) al mover cualquier columna que entra en la
        // fórmula; editar «Saldo» a mano sigue siendo la vía de fuerza bruta del panel.
        if (field != LedgerCampos.Saldo)
        {
            VacationLedgerBalance.Recalculate(row);
        }

        var now = clock.UtcStamp();
        row.CalculatedAt = now;

        // La bitácora persistente de ediciones manuales necesita su propia tabla (fase 2). Por ahora
        // se deja el evento estructurado en el log, sin tocar Auditoria_Discrepancias (tabla legada
        // que el reset de 4 capas eliminó) ni Vacaciones_Conciliacion (semántica de descuadres).
        logger.LogInformation(
            "Edición manual del ledger {LedgerId} del empleado {EmployeeId} ({Periodo}/{Bolsa}) por el usuario {PerformedByUserId}: " +
            "{Campo} pasó de {ValorAnterior} a {ValorNuevo}.",
            row.Id, row.EmployeeId, row.Period, row.BagType, performedByUserId, field, previous, request.Valor);

        await db.SaveChangesAsync(cancellationToken);

        return new LedgerCellUpdateResultDto(row.Id, field, previous, request.Valor, now);
    }

    private static async Task<EmpleadoWorkbenchDto?> FindEmployeeAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken)
    {
        var employee = await db.Employees.AsNoTracking()
            .Where(item => item.EmployeeId == employeeId && item.CompanyId == 2)
            .Select(item => new { item.EmployeeId, item.DocumentNumber, item.FullName, item.Status })
            .FirstOrDefaultAsync(cancellationToken);

        if (employee is null) return null;

        return new EmpleadoWorkbenchDto(
            employee.EmployeeId,
            employee.DocumentNumber,
            employee.FullName,
            0,
            employee.Status);
    }
}