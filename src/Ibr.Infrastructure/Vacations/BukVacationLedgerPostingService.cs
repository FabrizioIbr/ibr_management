using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Consumidor Buk ï¿½?' Ledger V2. Buk aporta solicitudes; el Ledger conserva la autoridad contable.
/// Desactivado para escrituras reales por configuraciÃ³n hasta validar apertura y persistencia.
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
        VacationProposalCaseKind.ConfianzaBaja,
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
        var proposalCache = new Dictionary<(int EmployeeId, int? Exclude), VacationFifoProposalDto?>();
        var employeeCache = new Dictionary<int, EmployeeContext?>();
        var existingGoce = await LoadExistingGoceAsync(db, requests, cancellationToken);
        var effectiveAssignments = await VacationEffectiveAssignments.LoadAsync(
            db, requests.Select(request => request.EmployeeId).Distinct().ToArray(),
            cancellationToken, goceOnly: true);
        var assignmentsByMovement = effectiveAssignments
            .GroupBy(row => row.MovementId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationEffectiveAssignmentRow>)group.ToList());
        var openingCutoffs = await LoadOpeningCutoffsAsync(
            db, requests.Select(request => request.EmployeeId).Distinct().ToArray(), cancellationToken);

        foreach (var request in requests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = await EvaluateAsync(
                request, today, existingGoce, assignmentsByMovement, proposalCache, employeeCache,
                openingCutoffs, cancellationToken);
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
        IReadOnlyDictionary<int, IReadOnlyList<VacationEffectiveAssignmentRow>> assignmentsByMovement,
        Dictionary<(int EmployeeId, int? Exclude), VacationFifoProposalDto?> proposalCache,
        Dictionary<int, EmployeeContext?> employeeCache,
        IReadOnlyDictionary<int, DateOnly> openingCutoffs,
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

        if (currentGoce is not null
            && currentGoce.OpeningRunId is { } openingRunId
            && (options.Value.OpeningRunId is null || options.Value.OpeningRunId == openingRunId)
            && Math.Abs(Math.Abs(currentGoce.Days) - effectiveDays) <= 0.01m)
        {
            return Item(request, currentGoce.VinculoLaboralId, VacationBukPostingAction.Skipped, effectiveDays,
                currentGoce.Period, [], "Ya incluido en la apertura oficial; sin cambio en Buk.");
        }

        if (openingCutoffs.TryGetValue(request.EmployeeId, out var openingCutoff))
        {
            if (currentGoce is null && request.EndDate <= openingCutoff)
            {
                return Item(request, null, VacationBukPostingAction.Skipped, effectiveDays, null, [],
                    $"Cubierta por la apertura {options.Value.OpeningRunId?.ToString() ?? "oficial"} " +
                    $"al {openingCutoff:yyyy-MM-dd}; no es un consumo nuevo.");
            }

            if (request.StartDate <= openingCutoff && request.EndDate > openingCutoff)
            {
                return Item(request, null, VacationBukPostingAction.Review, effectiveDays, null, [],
                    $"La solicitud cruza el corte de apertura {openingCutoff:yyyy-MM-dd}; requiere revisiÃ³n.");
            }
        }

        if (request.RequiereAuditoria == true
            || string.Equals(request.EstadoMapeo, VacationRequestMapeoEstado.Corte, StringComparison.OrdinalIgnoreCase)
            || string.Equals(request.EstadoMapeo, VacationRequestMapeoEstado.MapeadaTemp, StringComparison.OrdinalIgnoreCase))
        {
            return Item(request, null, VacationBukPostingAction.Review, effectiveDays, null, [],
                "Solicitud requiere auditorÃ­a o mapeo temporal.");
        }

        var inclusiveDays = request.EndDate.DayNumber - request.StartDate.DayNumber + 1;
        if (request.CalendarDays != inclusiveDays)
        {
            return Item(request, null, VacationBukPostingAction.Review, effectiveDays, null, [],
                $"CalendarDays {request.CalendarDays:0.##} no coincide con el rango inclusivo {inclusiveDays}; " +
                "WorkingDays no se usa como sustituto.");
        }

        if (await HasOverlapAsync(request, cancellationToken))
        {
            return Item(request, null, VacationBukPostingAction.Review, effectiveDays, null, [],
                "Solicitud solapada con otra solicitud aprobada.");
        }

        var context = await GetEmployeeContextAsync(request.EmployeeId, employeeCache, cancellationToken);
        if (context is null)
            return Item(request, null, VacationBukPostingAction.Review, effectiveDays, null, [],
                "No se pudo resolver un vÃ­nculo laboral inequÃ­voco.");

        VacationLaborLink? link;
        try
        {
            link = VacationLaborLinkResolver.ResolveForRequest(context.Links, request);
        }
        catch (Exception exception)
        {
            return Item(request, null, VacationBukPostingAction.Review, effectiveDays, null, [],
                exception.Message);
        }

        if (link is null)
            return Item(request, null, VacationBukPostingAction.Review, effectiveDays, null, [],
                "La solicitud no cae en un vÃ­nculo conocido.");

        var period = VacationPeriodResolver.Resolve(request.StartDate, context.Anchor);
        if (period is null)
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review, effectiveDays, null, [],
                "No se pudo resolver el perÃ­odo laboral.");

        // Solo una incidencia concreta del perÃ­odo/vÃ­nculo bloquea. Una clasificaciÃ³n histÃ³rica Baja
        // en otro perÃ­odo no impide publicar una solicitud aprobada vÃ¡lida.
        if (await HasPendingReviewAsync(request.EmployeeId, link.VinculoLaboralId, period.Label, cancellationToken))
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review, effectiveDays,
                period.Label, [], "El perÃ­odo tiene un asiento pendiente de revisiÃ³n.");

        if (effectiveDays <= 0m)
        {
            if (currentGoce is not null)
            {
                return await ReverseAsync(request, currentGoce, "Solicitud aÃºn futura; se revierte goce previo.",
                    cancellationToken);
            }

            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Reserved, 0m, period.Label, [],
                $"Reserva futura de {reservedDays:0.##} dÃ­as.");
        }

        var generation = await GetReversalGenerationAsync(request.VacationId, cancellationToken);
        var expectedKey = PostingKey(request, today, generation);
        var currentAllocations = currentGoce is null
            ? null
            : ResolveExistingAllocations(currentGoce, assignmentsByMovement, link.VinculoLaboralId);
        if (currentGoce is not null
            && string.Equals(currentGoce.PostingKey, expectedKey, StringComparison.OrdinalIgnoreCase)
            && SameLink(currentGoce, link.VinculoLaboralId)
            && currentAllocations is not null)
        {
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Skipped, effectiveDays,
                period.Label, [], "El goce ya estÃ¡ al dÃ­a.");
        }

        if (currentGoce is not null
            && Math.Abs(Math.Abs(currentGoce.Days) - effectiveDays) <= 0.00005m
            && SameLink(currentGoce, link.VinculoLaboralId)
            && currentAllocations is not null)
        {
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Skipped, effectiveDays,
                period.Label, [], "Los dÃ­as y la identidad contable no cambiaron; se conserva la atribuciÃ³n vigente.");
        }

        // Una reasignaciÃ³n/regularizaciÃ³n manual vÃ¡lida de Remuneraciones no se reemplaza por FIFO
        // automÃ¡tico mientras los dÃ­as efectivos no cambien. La sincronizaciÃ³n conserva la decisiÃ³n.
        if (currentGoce is not null
            && currentGoce.PreviousMovementId is not null
            && Math.Abs(Math.Abs(currentGoce.Days) - effectiveDays) <= 0.00005m)
        {
            if (!SameLink(currentGoce, link.VinculoLaboralId) || currentAllocations is null)
                return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review,
                    effectiveDays, period.Label, [],
                    "La reasignación manual vigente no tiene una identidad completa que permita conservarla.");
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Skipped, effectiveDays,
                period.Label, [], "Se conserva la asignaciÃ³n manual vigente de Remuneraciones.");
        }

        IReadOnlyList<VacationAssignedGoceAllocation> preservedAllocations = [];
        IReadOnlyDictionary<int, IReadOnlyList<VacationFifoFixedAllocation>>? fixedAllocations = null;
        if (currentGoce is not null)
        {
            var existingAllocations = currentAllocations;
            if (existingAllocations is null)
            {
                return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review,
                    effectiveDays, period.Label, [],
                    "El goce vigente no tiene una atribuciÃ³n completa y verificable para conservar.");
            }

            var daysToPreserve = Math.Min(effectiveDays, Math.Abs(currentGoce.Days));
            var preserved = TakeAllocations(existingAllocations, daysToPreserve);
            if (preserved is null)
            {
                return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review,
                    effectiveDays, period.Label, [], "No se pudo conservar la porciÃ³n ya contabilizada.");
            }
            preservedAllocations = preserved;
            if (preservedAllocations.Count > 0)
            {
                fixedAllocations = new Dictionary<int, IReadOnlyList<VacationFifoFixedAllocation>>
                {
                    [request.VacationId] = preservedAllocations.Select(item =>
                        new VacationFifoFixedAllocation(item.Bag, item.Period!, item.Days)).ToList(),
                };
            }
        }

        var proposal = await GetProposalAsync(
            request.EmployeeId,
            proposalCache,
            cancellationToken,
            excludeGoceForVacationId: currentGoce is null ? null : request.VacationId,
            fixedAllocations: fixedAllocations);
        if (proposal is null)
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review, effectiveDays, period.Label, [],
                "No se pudo calcular la propuesta FIFO.");

        var reviewCase = proposal.Casos.FirstOrDefault(item =>
            (item.VacationId == request.VacationId || item.VacationId is null)
            && ReviewKinds.Contains(item.Kind));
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
                period.Label, [], "La propuesta FIFO estÃ¡ en revisiÃ³n.");
        }

        var allocations = Allocate(proposalRequest, effectiveDays);
        if (allocations is null)
        {
            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review, effectiveDays,
                period.Label, [], "Las asignaciones FIFO no cubren los dÃ­as efectivos.");
        }

        var assignedInput = new VacationAssignedGoceInput(
            request.EmployeeId,
            request.VacationId,
            today,
            link.VinculoLaboralId,
            period.Label,
            expectedKey,
            effectiveDays,
            allocations);

        if (options.Value.DryRun)
        {
            try
            {
                await movements.ValidateGoceAvailabilityAsync(
                    assignedInput,
                    excludeMovementId: currentGoce?.Id,
                    cancellationToken);

                return Item(request, link.VinculoLaboralId, VacationBukPostingAction.DryRun, effectiveDays,
                    period.Label, allocations, currentGoce is null
                        ? "Se publicarÃ­a el goce efectivo."
                        : "Se revertirÃ­a y republicarÃ­a el goce en una transacciÃ³n.");
            }
            catch (Exception exception)
            {
                return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Review, effectiveDays,
                    period.Label, allocations, exception.Message);
            }
        }

        try
        {
            if (currentGoce is not null)
            {
                await movements.ReemplazarGoceAsignadoAsync(new VacationReplaceGoceInput(
                    currentGoce.Id,
                    $"BukReversal:{request.VacationId}:{currentGoce.Id}",
                    "ActualizaciÃ³n de solicitud Buk",
                    "BukLedger",
                    today,
                    assignedInput), cancellationToken, requireProjection: true);
            }
            else
            {
                await movements.RegistrarGoceAsignadoAsync(
                    assignedInput, cancellationToken, requireProjection: true);
            }

            return Item(request, link.VinculoLaboralId, VacationBukPostingAction.Posted, effectiveDays,
                period.Label, allocations, $"Reserva futura de {reservedDays:0.##} dÃ­as.");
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

    private async Task<bool> HasPendingReviewAsync(
        int employeeId,
        string vinculoLaboralId,
        string earningPeriodId,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await VacationOpeningReviewPolicy.HasPendingReviewAsync(
            db, employeeId, vinculoLaboralId, earningPeriodId, cancellationToken);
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
        decimal daysToAllocate)
    {
        var grouped = new Dictionary<(string Bag, string? Period), decimal>();
        var order = new List<(string Bag, string? Period)>();
        var remaining = daysToAllocate;

        foreach (var assignment in request.Assignments.OrderBy(item => item.From))
        {
            if (remaining <= 0m) break;
            var take = Math.Min(assignment.Days, remaining);
            if (take <= 0m) continue;

            var key = (assignment.Bag, assignment.Period);
            if (!grouped.ContainsKey(key))
            {
                grouped[key] = 0m;
                order.Add(key);
            }

            grouped[key] += take;
            remaining -= take;
        }

        return remaining > 0.00005m
            ? null
            : order.Select(key => new VacationAssignedGoceAllocation(
                key.Bag, key.Period, grouped[key])).ToList();
    }

    private static IReadOnlyList<VacationAssignedGoceAllocation>? ResolveExistingAllocations(
        VacationMovement movement,
        IReadOnlyDictionary<int, IReadOnlyList<VacationEffectiveAssignmentRow>> assignmentsByMovement,
        string vinculoLaboralId)
    {
        IReadOnlyList<VacationEffectiveAssignmentRow> rows = assignmentsByMovement
            .GetValueOrDefault(movement.Id, []);
        if (rows.Count == 0)
        {
            if (movement.Bag is null || string.IsNullOrWhiteSpace(movement.Period)
                || !SameKey(movement.VinculoLaboralId, vinculoLaboralId)) return null;
            return [new VacationAssignedGoceAllocation(movement.Bag, movement.Period, Math.Abs(movement.Days))];
        }

        if (rows.Any(row => string.IsNullOrWhiteSpace(row.Period)
                            || !SameKey(row.VinculoLaboralId ?? movement.VinculoLaboralId, vinculoLaboralId)))
            return null;

        var allocations = rows.Select(row => new VacationAssignedGoceAllocation(
            row.Bag, row.Period!, row.Days)).ToList();
        if (Math.Abs(allocations.Sum(item => item.Days) - Math.Abs(movement.Days)) > 0.00005m)
            return null;
        return allocations;
    }

    private static IReadOnlyList<VacationAssignedGoceAllocation>? TakeAllocations(
        IReadOnlyList<VacationAssignedGoceAllocation> allocations,
        decimal days)
    {
        var remaining = days;
        var result = new List<VacationAssignedGoceAllocation>();
        foreach (var allocation in allocations)
        {
            if (remaining <= 0m) break;
            var take = Math.Min(allocation.Days, remaining);
            if (take > 0m)
                result.Add(allocation with { Days = take });
            remaining -= take;
        }
        return remaining > 0.00005m ? null : CombineAllocations([], result);
    }

    private static IReadOnlyList<VacationAssignedGoceAllocation> CombineAllocations(
        IReadOnlyList<VacationAssignedGoceAllocation> first,
        IReadOnlyList<VacationAssignedGoceAllocation> second)
    {
        var grouped = new Dictionary<(string Bag, string? Period), decimal>();
        var order = new List<(string Bag, string? Period)>();
        foreach (var allocation in first.Concat(second))
        {
            var key = (allocation.Bag, allocation.Period);
            if (!grouped.ContainsKey(key))
            {
                grouped.Add(key, 0m);
                order.Add(key);
            }
            grouped[key] += allocation.Days;
        }
        return order.Select(key => new VacationAssignedGoceAllocation(
            key.Bag, key.Period, grouped[key])).ToList();
    }

    private static bool SameLink(VacationMovement movement, string vinculoLaboralId) =>
        SameKey(movement.VinculoLaboralId, vinculoLaboralId);

    private static bool SameKey(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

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
        Dictionary<(int EmployeeId, int? Exclude), VacationFifoProposalDto?> cache,
        CancellationToken cancellationToken,
        int? excludeGoceForVacationId = null,
        IReadOnlyDictionary<int, IReadOnlyList<VacationFifoFixedAllocation>>? fixedAllocations = null)
    {
        if (fixedAllocations is { Count: > 0 })
        {
            try
            {
                // Una solicitud en curso reserva primero su atribuciÃ³n ya contabilizada y solo
                // propone FIFO para el incremento. No reutilizar una propuesta previa para este caso.
                return await fifoProposal.ProposeAsync(
                    employeeId, cancellationToken, excludeGoceForVacationId, fixedAllocations);
            }
            catch
            {
                return null;
            }
        }

        var cacheKey = (employeeId, excludeGoceForVacationId);
        if (cache.TryGetValue(cacheKey, out var cached)) return cached;

        try
        {
            // Cuando excludeGoceForVacationId es null, la propuesta calcula y descuenta en una
            // sola pasada todas las solicitudes pendientes del empleado, ordenadas por fecha.
            // Reutilizar ese resultado dentro de esta corrida conserva ese reparto acumulativo;
            // cada solicitud con goce actual tiene una clave de exclusión propia y se recalcula.
            var proposal = await fifoProposal.ProposeAsync(
                employeeId, cancellationToken, excludeGoceForVacationId);
            cache[cacheKey] = proposal;
            return proposal;
        }
        catch
        {
            cache[cacheKey] = null;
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
            
            .ToListAsync(cancellationToken);

        var ids = approved.Select(request => request.VacationId)
            .Union(goceIds)
            
            .ToList();

        var all = await db.VacationRequests
            .AsNoTracking()
            .Where(request => ids.Contains(request.VacationId))
            .OrderBy(request => request.VacationId)
            .ToListAsync(cancellationToken);

        return all;
    }

    private async Task<Dictionary<int, DateOnly>> LoadOpeningCutoffsAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        CancellationToken cancellationToken)
    {
        if (employeeIds.Count == 0) return [];

        var ids = employeeIds.ToArray();
        var openingRunId = options.Value.OpeningRunId;
        var rows = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente
                               && (movement.ReferenceType == VacationMovementReference.Apertura
                                   || movement.SourceSystem == VacationMovementSource.Opening
                                   || (openingRunId != null && movement.OpeningRunId == openingRunId)))
            .GroupBy(movement => movement.EmployeeId)
            .Select(group => new { EmployeeId = group.Key, Cutoff = group.Max(movement => movement.Date) })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(row => row.EmployeeId, row => row.Cutoff);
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
                               && ids.Contains(movement.ReferenceId.Value)
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);

        var reversedDaysByMovement = rows
            .Where(movement => movement.ReversalOfMovementId is not null)
            .GroupBy(movement => movement.ReversalOfMovementId!.Value)
            .ToDictionary(group => group.Key, group => group.Sum(item => Math.Abs(item.Days)));

        return rows
            .Where(movement => movement.ReversalOfMovementId is null
                               && movement.Days < 0m
                               && Math.Abs(movement.Days)
                                  - reversedDaysByMovement.GetValueOrDefault(movement.Id) > 0.00005m)
            .Select(movement =>
            {
                var effective = Math.Abs(movement.Days)
                                - reversedDaysByMovement.GetValueOrDefault(movement.Id);
                movement.Days = -effective;
                return movement;
            })
            .GroupBy(movement => movement.ReferenceId!.Value)
            .ToDictionary(group => group.Key, group => group.First());
    }

    private async Task<int> GetReversalGenerationAsync(int vacationId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.VacationMovements
            .AsNoTracking()
            .CountAsync(movement => movement.Type == VacationMovementType.Goce
                                    && movement.ReferenceType == VacationMovementReference.Solicitud
                                    && movement.ReferenceId == vacationId
                                    && movement.ReversalOfMovementId != null
                                    && movement.State == VacationMovementState.Vigente,
                cancellationToken);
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

    private static string PostingKey(VacationRequest request, DateOnly today, int generation)
    {
        var effectiveEnd = request.EndDate < today ? request.EndDate : today;
        var approval = request.ApprovedAt?.Ticks ?? request.RequestedAt?.Ticks ?? 0;
        return $"BukRequest:{request.VacationId}:{request.StartDate:yyyyMMdd}:{request.EndDate:yyyyMMdd}:" +
               $"{effectiveEnd:yyyyMMdd}:{request.CalendarDays:0.##}:{approval}:{generation}";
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

