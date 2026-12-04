using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Consumidor Buk → Ledger V2. Buk aporta solicitudes; el Ledger conserva la autoridad contable.
/// Desactivado para escrituras reales por configuración hasta validar apertura y persistencia.
/// </summary>
public sealed class BukVacationLedgerPostingService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationFifoProposalService fifoProposal,
    IVacationMovementService movements,
    TimeProvider clock,
    IOptions<VacationBukLedgerOptions> options) : IVacationBukLedgerPostingService
{
    private static readonly HashSet<string> ReviewKinds =
    [
        VacationProposalCaseKind.Solapada,
        VacationProposalCaseKind.DiasInconsistentes,
        VacationProposalCaseKind.SinSaldo,
        VacationProposalCaseKind.CruzaCorteApertura,
        VacationProposalCaseKind.SolicitudHistorica,
        VacationProposalCaseKind.Reasignada,
    ];

    public async Task<VacationBukPostingResult> ProcessAsync(
        int? employeeId = null,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
        {
            return new VacationBukPostingResult(
                false, options.Value.DryRun, 0, 0, 0, 0, 0, 0, 0, []);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var today = clock.PeruToday();
        var requests = await LoadRequestsAsync(db, employeeId, options.Value.MaxRequests, cancellationToken);

        var items = new List<VacationBukPostingItem>();
        var proposalCache = new Dictionary<int, VacationFifoProposalDto?>();
        var employeeCache = new Dictionary<int, EmployeeContext?>();
        var existingGoce = await LoadExistingGoceAsync(db, requests, cancellationToken);

        foreach (var request in requests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = await EvaluateAsync(
                request, today, existingGoce, proposalCache, employeeCache, cancellationToken);
            items.Add(item);
        }

        return new VacationBukPostingResult(
            true,
            options.Value.DryRun,
            items.Count,
            items.Count(item => item.Action == VacationBukPostingAction.Posted),
            items.Count(item => item.Action == VacationBukPostingAction.Reversed),
            items.Count(item => item.Action == VacationBukPostingAction.Reserved),
            items.Count(item => item.Action == VacationBukPostingAction.DryRun),
            items.Count(item => item.Action == VacationBukPostingAction.Review),
            items.Count(item => item.Action == VacationBukPostingAction.Skipped),
            items);
    }

    private async Task<VacationBukPostingItem> EvaluateAsync(
        VacationRequest request,
        DateOnly today,
        IReadOnlyDictionary<int, VacationMovement> existingGoce,
        Dictionary<int, VacationFifoProposalDto?> proposalCache,
        Dictionary<int, EmployeeContext?> employeeCache,
        CancellationToken cancellationToken)
    {
        existingGoce.TryGetValue(request.VacationId, out var currentGoce);
        var effectiveDays = EffectiveDays(request, today);
        var reservedDays = Math.Max(0m, request.CalendarDays - effectiveDays);
        var approved = string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase);

        if (!approved)
        {
            if (currentGoce is null)
                return Item(request, null, VacationBukPostingAction.Skipped, null, null, [], "Solicitud no aprobada.");

            return await ReverseAsync(request, currentGoce, "Solicitud no aprobada; se revierte el goce.", cancellationToken);
        }

        if (request.RequiereAuditoria == true
            || string.Equals(request.EstadoMapeo, VacationRequestMapeoEstado.Corte, StringComparison.OrdinalIgnoreCase)
            || string.Equals(request.EstadoMapeo, VacationRequestMapeoEstado.MapeadaTemp, StringComparison.OrdinalIgnoreCase))
        {
            return Item(request, null, VacationBukPostingAction.Review, effectiveDays, null, [],
                "Solicitud requiere auditoría o mapeo temporal.");
        }

        if (await HasOverlapAsync(request, cancellationToken))
        {
            return Item(request, null, VacationBukPostingAction.Review, effectiveDays, null, [],
                "Solicitud solapada con otra solicitud aprobada.");
        }

        var context = await GetEmployeeContextAsync(request.EmployeeId, employeeCache, cancellationToken);
        if (context is null)
            return Item(request, null, VacationBukPostingAction.Review, effectiveDays, null, [],
                "No se pudo resolver un vínculo laboral inequívoco.");

        var link = VacationLaborLinkResolver.ResolveForRequest(context.Links, request);
        if (link is null)
            return Item(request, null, VacationBukPostingAction.Review, effectiveDays, null, [],
                "La solicitud no cae en un vínculo conocido.");

        var period = VacationPeriodResolver.Resolve(request.StartDate, context.Anchor);
        if (period is null)
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review, effectiveDays, null, [],
                "No se pudo resolver el período laboral.");

        if (effectiveDays <= 0m)
        {
            if (currentGoce is not null)
            {
                return await ReverseAsync(request, currentGoce, "Solicitud aún futura; se revierte goce previo.",
                    cancellationToken);
            }

            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Reserved, 0m, period.Label, [],
                $"Reserva futura de {reservedDays:0.##} días.");
        }

        var expectedKey = PostingKey(request, today);
        if (currentGoce is not null
            && string.Equals(currentGoce.PostingKey, expectedKey, StringComparison.OrdinalIgnoreCase))
        {
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Skipped, effectiveDays,
                period.Label, [], "El goce ya está al día.");
        }

        if (currentGoce is not null && options.Value.DryRun)
        {
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.DryRun, effectiveDays,
                period.Label, [], "Se revertiría y republicaría el goce con el nuevo corte efectivo.");
        }

        if (currentGoce is not null)
        {
            await movements.RegistrarReversoAsync(new VacationReversalInput(
                currentGoce.Id,
                "Actualización de solicitud Buk",
                "BukLedger",
                today,
                $"BukReversal:{request.VacationId}:{currentGoce.Id}"), cancellationToken);
            proposalCache.Remove(request.EmployeeId);
        }

        if (options.Value.DryRun && currentGoce is null)
        {
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.DryRun, effectiveDays,
                period.Label, [], "Se publicaría el goce efectivo.");
        }

        var proposal = await GetProposalAsync(request.EmployeeId, proposalCache, cancellationToken);
        if (proposal is null)
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review, effectiveDays, period.Label, [],
                "No se pudo calcular la propuesta FIFO.");

        var reviewCase = proposal.Casos.FirstOrDefault(item =>
            item.VacationId == request.VacationId && ReviewKinds.Contains(item.Kind));
        if (reviewCase is not null)
        {
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review, effectiveDays,
                period.Label, [], reviewCase.Detail);
        }

        var proposalRequest = proposal.Solicitudes.FirstOrDefault(item => item.VacationId == request.VacationId);
        if (proposalRequest is null || proposalRequest.Assignments.Count == 0)
        {
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review, effectiveDays,
                period.Label, [], "La solicitud no tiene asignaciones FIFO disponibles.");
        }

        if (string.Equals(proposalRequest.Status, VacationProposalStatus.Revision, StringComparison.OrdinalIgnoreCase))
        {
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review, effectiveDays,
                period.Label, [], "La propuesta FIFO está en revisión.");
        }

        var allocations = Allocate(proposalRequest, effectiveDays);
        if (allocations is null)
        {
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review, effectiveDays,
                period.Label, [], "Las asignaciones FIFO no cubren los días efectivos.");
        }

        try
        {
            await movements.RegistrarGoceAsignadoAsync(new VacationAssignedGoceInput(
                request.EmployeeId,
                request.VacationId,
                today,
                link.VinculoLaboralId,
                period.Label,
                expectedKey,
                effectiveDays,
                allocations), cancellationToken);

            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Posted, effectiveDays,
                period.Label, allocations, $"Reserva futura de {reservedDays:0.##} días.");
        }
        catch (Exception exception)
        {
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review, effectiveDays,
                period.Label, allocations, exception.Message);
        }
    }

    private async Task<VacationBukPostingItem> ReverseAsync(
        VacationRequest request,
        VacationMovement currentGoce,
        string detail,
        CancellationToken cancellationToken)
    {
        if (options.Value.DryRun)
            return Item(request, currentGoce.VinculoLaboralId, VacationBukPostingAction.DryRun,
                Math.Abs(currentGoce.Days), currentGoce.Period, [], detail);

        var existingReversal = await FindReversalAsync(currentGoce.Id, cancellationToken);
        if (existingReversal is null)
        {
            await movements.RegistrarReversoAsync(new VacationReversalInput(
                currentGoce.Id,
                detail,
                "BukLedger",
                clock.PeruToday(),
                $"BukReversal:{request.VacationId}:{currentGoce.Id}"), cancellationToken);
        }

        return Item(request, currentGoce.VinculoLaboralId, VacationBukPostingAction.Reversed,
            Math.Abs(currentGoce.Days), currentGoce.Period, [], detail);
    }

    private async Task<VacationMovement?> FindReversalAsync(int movementId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.VacationMovements
            .AsNoTracking()
            .FirstOrDefaultAsync(movement => movement.ReversalOfMovementId == movementId
                                             && movement.State == VacationMovementState.Vigente,
                cancellationToken);
    }

    private static IReadOnlyList<VacationAssignedGoceAllocation>? Allocate(
        VacationProposalRequestDto request,
        decimal effectiveDays)
    {
        var allocations = new List<VacationAssignedGoceAllocation>();
        var remaining = effectiveDays;

        foreach (var assignment in request.Assignments.OrderBy(item => item.From))
        {
            if (remaining <= 0m) break;
            var take = Math.Min(assignment.Days, remaining);
            if (take <= 0m) continue;
            allocations.Add(new VacationAssignedGoceAllocation(assignment.Bag, assignment.Period, take));
            remaining -= take;
        }

        return remaining > 0.01m ? null : allocations;
    }

    private async Task<bool> HasOverlapAsync(
        VacationRequest request,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.VacationRequests
            .AsNoTracking()
            .AnyAsync(other => other.VacationId != request.VacationId
                               && other.EmployeeId == request.EmployeeId
                               && other.Status == "approved"
                               && other.StartDate <= request.EndDate
                               && request.StartDate <= other.EndDate,
                cancellationToken);
    }

    private async Task<VacationFifoProposalDto?> GetProposalAsync(
        int employeeId,
        Dictionary<int, VacationFifoProposalDto?> cache,
        CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(employeeId, out var cached)) return cached;

        try
        {
            var proposal = await fifoProposal.ProposeAsync(employeeId, cancellationToken);
            cache[employeeId] = proposal;
            return proposal;
        }
        catch
        {
            cache[employeeId] = null;
            return null;
        }
    }

    private async Task<EmployeeContext?> GetEmployeeContextAsync(
        int employeeId,
        Dictionary<int, EmployeeContext?> cache,
        CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(employeeId, out var cached)) return cached;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employee = await db.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == employeeId, cancellationToken);
        if (employee is null)
        {
            cache[employeeId] = null;
            return null;
        }

        var periods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(item => item.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);

        try
        {
            var links = VacationLaborLinkResolver.Resolve(employee, periods);
            var anchor = VacationPeriodResolver.ResolveAnchor(employee.HireDate, periods);
            if (anchor is null)
            {
                cache[employeeId] = null;
                return null;
            }

            var context = new EmployeeContext(links, anchor.Value);
            cache[employeeId] = context;
            return context;
        }
        catch
        {
            cache[employeeId] = null;
            return null;
        }
    }

    private async Task<List<VacationRequest>> LoadRequestsAsync(
        IbrDbContext db,
        int? employeeId,
        int maxRequests,
        CancellationToken cancellationToken)
    {
        var approved = await db.VacationRequests
            .AsNoTracking()
            .Where(request => (employeeId == null || request.EmployeeId == employeeId)
                              && request.Status == "approved")
            .OrderBy(request => request.VacationId)
            .Take(maxRequests)
            .ToListAsync(cancellationToken);

        var goceIds = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => (employeeId == null || movement.EmployeeId == employeeId)
                               && movement.Type == VacationMovementType.Goce
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId != null
                               && movement.State == VacationMovementState.Vigente)
            .Select(movement => movement.ReferenceId!.Value)
            .Distinct()
            .Take(maxRequests)
            .ToListAsync(cancellationToken);

        var ids = approved.Select(request => request.VacationId)
            .Union(goceIds)
            .Take(maxRequests)
            .ToList();

        var all = await db.VacationRequests
            .AsNoTracking()
            .Where(request => ids.Contains(request.VacationId))
            .OrderBy(request => request.VacationId)
            .ToListAsync(cancellationToken);

        return all;
    }

    private async Task<Dictionary<int, VacationMovement>> LoadExistingGoceAsync(
        IbrDbContext db,
        IReadOnlyList<VacationRequest> requests,
        CancellationToken cancellationToken)
    {
        var ids = requests.Select(request => request.VacationId).ToList();
        var rows = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.Type == VacationMovementType.Goce
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId != null
                               && movement.ReversalOfMovementId == null
                               && movement.Days < 0m
                               && ids.Contains(movement.ReferenceId.Value)
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);

        return rows.GroupBy(movement => movement.ReferenceId!.Value)
            .ToDictionary(group => group.Key, group => group.First());
    }

    private static decimal EffectiveDays(VacationRequest request, DateOnly today)
    {
        if (request.StartDate > today) return 0m;
        if (request.EndDate <= today) return request.CalendarDays;

        var total = request.EndDate.DayNumber - request.StartDate.DayNumber + 1;
        var effective = today.DayNumber - request.StartDate.DayNumber + 1;
        if (total <= 0) return 0m;

        return decimal.Round(request.CalendarDays * effective / total, 2, MidpointRounding.AwayFromZero);
    }

    private static string PostingKey(VacationRequest request, DateOnly today)
    {
        var effectiveEnd = request.EndDate < today ? request.EndDate : today;
        return $"BukRequest:{request.VacationId}:{request.StartDate:yyyyMMdd}:{request.EndDate:yyyyMMdd}:" +
               $"{effectiveEnd:yyyyMMdd}:{request.CalendarDays:0.##}";
    }

    private static VacationBukPostingItem Item(
        VacationRequest request,
        string? vinculo,
        string action,
        decimal? days,
        string? period,
        IReadOnlyList<VacationAssignedGoceAllocation> allocations,
        string? detail) =>
        new(request.VacationId, request.EmployeeId, vinculo, action, days, period, allocations, detail);

    private sealed record EmployeeContext(
        IReadOnlyList<VacationLaborLink> Links,
        DateOnly Anchor);
}
