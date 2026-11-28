using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Borradores de asignación. Lee la matriz y la propuesta FIFO, pero solo escribe en
/// <c>Vacaciones_AsignacionBorrador</c>: no crea Goces ni modifica saldos.
/// </summary>
public sealed class VacationDraftService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationMatrixService matrixService,
    IVacationFifoProposalService proposalService,
    IImpersonationWriteGuard writeGuard,
    TimeProvider clock) : IVacationDraftService
{
    public async Task<VacationDraftBoardDto> GetBoardAsync(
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

        var matrix = await matrixService.GetMatrixAsync(employeeId, cancellationToken);
        var proposal = await proposalService.ProposeAsync(employeeId, cancellationToken);

        var drafts = await db.VacationAssignmentDrafts
            .AsNoTracking()
            .Where(draft => draft.EmployeeId == employeeId)
            .OrderBy(draft => draft.VacationId)
            .ThenBy(draft => draft.Period)
            .ThenBy(draft => draft.Bag)
            .ToListAsync(cancellationToken);

        var allRequests = proposal.Solicitudes
            .Select(item => new VacationDraftRequestDto(
                item.VacationId,
                item.StartDate,
                item.EndDate,
                item.Days,
                item.Status,
                item.Assignments
                    .Select(allocation => new VacationDraftSuggestionDto(
                        allocation.Bag,
                        allocation.Period,
                        allocation.Days,
                        allocation.EsAdelantada))
                    .ToList()))
            .ToList();

        var draftRequestIds = drafts.Select(draft => draft.VacationId).ToHashSet();
        var pendingRequests = allRequests
            .Where(request => !draftRequestIds.Contains(request.VacationId))
            .ToList();

        var cells = BuildCells(matrix, drafts);
        var warnings = BuildWarnings(proposal, allRequests, drafts, cells);

        return new VacationDraftBoardDto(
            employeeId,
            employee.FullName,
            employee.DocumentNumber,
            clock.PeruToday(),
            pendingRequests,
            drafts.Select(ToDto).ToList(),
            cells,
            warnings);
    }

    public async Task<VacationDraftBoardDto> SaveAsync(
        VacationDraftSaveInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Author))
            throw new InvalidOperationException("El borrador exige autor.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var employeeExists = await db.Employees
            .AsNoTracking()
            .AnyAsync(employee => employee.EmployeeId == input.EmployeeId
                                  && employee.CompanyId == 2
                                  && employee.Status == "activo", cancellationToken);
        if (!employeeExists)
            throw new InvalidOperationException($"El empleado {input.EmployeeId} no existe o no está activo.");

        var requestDays = await db.VacationRequests
            .AsNoTracking()
            .Where(request => request.EmployeeId == input.EmployeeId)
            .Select(request => new { request.VacationId, request.CalendarDays })
            .ToDictionaryAsync(item => item.VacationId, item => item.CalendarDays, cancellationToken);

        foreach (var line in input.Lineas)
        {
            if (line.Days <= 0m)
                throw new InvalidOperationException("Los días del borrador deben ser mayores que cero.");
            EnsureBag(line.Bag);
            if (string.IsNullOrWhiteSpace(line.Period))
                throw new InvalidOperationException("Cada línea del borrador exige un periodo.");
            if (!requestDays.ContainsKey(line.VacationId))
                throw new InvalidOperationException(
                    $"La solicitud {line.VacationId} no pertenece al empleado {input.EmployeeId}.");
        }

        foreach (var group in input.Lineas.GroupBy(line => line.VacationId))
        {
            var total = group.Sum(line => line.Days);
            var allowed = requestDays[group.Key];
            if (total > allowed)
                throw new InvalidOperationException(
                    $"La solicitud {group.Key} tiene {allowed:0.##} días y el borrador suma {total:0.##}.");
        }

        var now = clock.UtcStamp();
        var lines = input.Lineas
            .Select(line => new VacationAssignmentDraft
            {
                EmployeeId = input.EmployeeId,
                VacationId = line.VacationId,
                Period = line.Period,
                Bag = line.Bag,
                EsAcumulada = line.EsAcumulada,
                Days = line.Days,
                Author = input.Author,
                CreatedAt = now,
                UpdatedAt = now,
            })
            .ToList();

        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var existing = await db.VacationAssignmentDrafts
                    .Where(draft => draft.EmployeeId == input.EmployeeId)
                    .ToListAsync(cancellationToken);
                db.VacationAssignmentDrafts.RemoveRange(existing);
                await db.SaveChangesAsync(cancellationToken);

                db.VacationAssignmentDrafts.AddRange(lines);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });

        return await GetBoardAsync(input.EmployeeId, cancellationToken);
    }

    public async Task<VacationDraftBoardDto> ClearAsync(
        int employeeId,
        string author,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(author))
            throw new InvalidOperationException("Limpiar el borrador exige autor.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existing = await db.VacationAssignmentDrafts
            .Where(draft => draft.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);

        if (existing.Count > 0)
        {
            db.VacationAssignmentDrafts.RemoveRange(existing);
            await db.SaveChangesAsync(cancellationToken);
        }

        return await GetBoardAsync(employeeId, cancellationToken);
    }

    private static IReadOnlyList<VacationDraftCellDto> BuildCells(
        VacationMatrixDto matrix,
        IReadOnlyList<VacationAssignmentDraft> drafts)
    {
        var declared = matrix.Rows.ToDictionary(
            row => (row.Period, row.Bag, row.EsAcumulada),
            row => row);

        var draftTotals = drafts
            .GroupBy(draft => (draft.Period, draft.Bag, draft.EsAcumulada))
            .ToDictionary(group => group.Key, group => group.Sum(draft => draft.Days));

        var keys = declared.Keys.Union(draftTotals.Keys);

        return keys
            .Select(key =>
            {
                declared.TryGetValue(key, out var row);
                var declarado = row is null
                    ? 0m
                    : row.Bag == VacationMovementBag.Adelantada
                        ? row.Adelantadas
                        : row.Tomadas;
                var enBorrador = draftTotals.GetValueOrDefault(key);
                var comparable = declarado > 0m && enBorrador > 0m;
                var diferencia = comparable ? declarado - enBorrador : 0m;
                var cuadra = !comparable || diferencia == 0m;
                return new VacationDraftCellDto(
                    key.Period,
                    key.Bag,
                    key.EsAcumulada,
                    declarado,
                    enBorrador,
                    diferencia,
                    cuadra,
                    row?.Excede ?? false,
                    row?.MotivoExceso);
            })
            .OrderByDescending(cell => cell.Period)
            .ThenBy(cell => cell.Bag)
            .ToList();
    }

    private static IReadOnlyList<VacationDraftWarningDto> BuildWarnings(
        VacationFifoProposalDto proposal,
        IReadOnlyList<VacationDraftRequestDto> requests,
        IReadOnlyList<VacationAssignmentDraft> drafts,
        IReadOnlyList<VacationDraftCellDto> cells)
    {
        var warnings = proposal.Casos
            .Select(item => new VacationDraftWarningDto(item.VacationId, item.Kind, item.Detail))
            .ToList();

        var draftByRequest = drafts
            .GroupBy(draft => draft.VacationId)
            .ToDictionary(group => group.Key, group => group.Sum(draft => draft.Days));

        foreach (var request in requests)
        {
            var total = draftByRequest.GetValueOrDefault(request.VacationId);
            if (total > request.Days)
            {
                warnings.Add(new VacationDraftWarningDto(
                    request.VacationId,
                    "BorradorExcedeSolicitud",
                    $"El borrador suma {total:0.##} días y la solicitud tiene {request.Days:0.##}."));
            }
        }

        foreach (var cell in cells.Where(cell => !cell.Cuadra))
        {
            warnings.Add(new VacationDraftWarningDto(
                null,
                "CeldaNoCuadra",
                $"{cell.Bag}/{cell.Period ?? "sin periodo"}: declarado {cell.Declarado:0.##}, " +
                $"borrador {cell.EnBorrador:0.##}, diferencia {cell.Diferencia:0.##}."));
        }

        return warnings;
    }

    private static VacationDraftLineDto ToDto(VacationAssignmentDraft draft) =>
        new(draft.Id,
            draft.VacationId,
            draft.Bag,
            draft.Period,
            draft.EsAcumulada,
            draft.Days,
            draft.Author,
            draft.UpdatedAt);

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
