using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>Aplicación focalizada de un plan aprobado, en transacción por colaborador.</summary>
public sealed class VacationLedgerRegularizationApplyService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    VacationLedgerRegularizationSimulationService simulator,
    IImpersonationWriteGuard writeGuard,
    TimeProvider clock)
{
    public async Task<VacationLedgerRegularizationApplyResult> ExecuteAsync(
        VacationLedgerRegularizationApplyCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.EmployeeId <= 0) throw new ArgumentOutOfRangeException(nameof(command.EmployeeId));
        if (command.DryRun)
        {
            var preview = await simulator.SimulateAsync(command.EmployeeId, command.RightTargets,
                command.RequestTargets, command.AggregateTargets, cancellationToken);
            return new VacationLedgerRegularizationApplyResult("DryRun", preview, 0, 0, 0);
        }

        if (!command.CandidateApproved || string.IsNullOrWhiteSpace(command.ApprovedSimulationKey)
            || string.IsNullOrWhiteSpace(command.Actor))
            throw new InvalidOperationException("La persistencia exige aprobación explícita del candidato, huella revisada y actor.");
        if (command.ApprovedSimulationKey!.Length != 64
            || command.ApprovedSimulationKey.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidOperationException("La huella aprobada debe ser el SHA-256 completo de la simulación.");
        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken);

        var alreadyApplied = await db.VacationMovements.AsNoTracking()
            .AnyAsync(movement => movement.EmployeeId == command.EmployeeId
                && movement.State == VacationMovementState.Vigente
                && movement.PostingKey != null
                && movement.PostingKey.Contains(command.ApprovedSimulationKey), cancellationToken);
        if (alreadyApplied)
        {
            var replacementTargets = new List<VacationRegularizationRequestTarget>(command.RequestTargets.Count);
            foreach (var target in command.RequestTargets)
            {
                var postingKey = $"RegularizeGoce:{command.ApprovedSimulationKey}:{target.VacationId}:replace";
                var replacementId = await db.VacationMovements.AsNoTracking()
                    .Where(movement => movement.EmployeeId == command.EmployeeId && movement.PostingKey == postingKey)
                    .Select(movement => (int?)movement.Id).SingleOrDefaultAsync(cancellationToken);
                replacementTargets.Add(replacementId.HasValue ? target with { MovementId = replacementId.Value } : target);
            }
            var settledAggregates = command.AggregateTargets?.Select(item => item with
                { CurrentDays = item.TargetDays }).ToList();
            var current = await simulator.SimulateAsync(db, command.EmployeeId, command.RightTargets,
                replacementTargets, settledAggregates, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new VacationLedgerRegularizationApplyResult("YaAplicada", current, 0, 0, 0);
        }

        var simulation = await simulator.SimulateAsync(db, command.EmployeeId, command.RightTargets,
            command.RequestTargets, command.AggregateTargets, cancellationToken);
        if (simulation.Status != "Regularizable"
            || !string.Equals(simulation.SimulationKey, command.ApprovedSimulationKey, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("El estado contable o la evidencia cambió desde la aprobación; vuelva a simular y revisar el candidato.");

        var now = clock.UtcStamp();
        var today = clock.PeruToday();
        var sourceIds = simulation.MovementProposals.Where(item => item.ReversesMovementId.HasValue)
            .Select(item => item.ReversesMovementId!.Value).Distinct().ToArray();
        var originals = await db.VacationMovements
            .Where(movement => movement.EmployeeId == command.EmployeeId && sourceIds.Contains(movement.Id))
            .ToDictionaryAsync(movement => movement.Id, cancellationToken);
        var replacements = new Dictionary<int, VacationMovement>();
        foreach (var proposal in simulation.MovementProposals)
        {
            VacationMovement movement;
            if (proposal.Kind == "ReversoGoce")
            {
                var original = originals[proposal.ReversesMovementId!.Value];
                movement = Copy(original);
                movement.Days = proposal.Days;
                movement.ReversalOfMovementId = original.Id;
                movement.SourceRecordKey = "Regularizacion:ReversoGoce";
            }
            else if (proposal.Kind == "GoceReasignado")
            {
                var original = originals[proposal.ReversesMovementId!.Value];
                var target = command.RequestTargets.Single(item => proposal.PostingKey.Contains($":{item.VacationId}:replace"));
                movement = Copy(original);
                movement.Days = proposal.Days;
                movement.ReversalOfMovementId = null;
                movement.PreviousMovementId = original.Id;
                movement.Bag = target.Assignments.Count == 1 ? target.Assignments[0].Bag : null;
                movement.Period = target.Assignments.Count == 1 ? target.Assignments[0].Period : null;
                movement.SourceRecordKey = "Regularizacion:GoceReasignado";
                replacements[target.VacationId] = movement;
            }
            else
            {
                movement = new VacationMovement
                {
                    EmployeeId = command.EmployeeId,
                    Type = proposal.Kind == "AjusteDerecho" && proposal.Days > 0m
                        ? VacationMovementType.Devengo : VacationMovementType.Ajuste,
                    Bag = VacationMovementBag.Legales,
                    Period = proposal.Period,
                    Date = today,
                    Days = proposal.Days,
                    ReferenceType = proposal.Kind == "AjusteConsumoAgregado"
                        ? VacationMovementReference.Apertura
                        : proposal.ClosureId.HasValue ? VacationMovementReference.Cierre : VacationMovementReference.Manual,
                    ReferenceId = proposal.ClosureId,
                    Reason = $"Regularización aprobada {simulation.SimulationKey}",
                    State = VacationMovementState.Vigente,
                    CreatedBy = command.Actor!.Trim(),
                    CreatedAt = now,
                    VinculoLaboralId = IdentityFor(proposal, command),
                    EarningPeriodId = EarningPeriodFor(proposal, command),
                    PostingKey = proposal.PostingKey,
                    SourceSystem = VacationMovementSource.Ibr,
                    SourceRecordKey = proposal.Kind == "AjusteConsumoAgregado"
                        ? VacationOpeningComponent.GoceMacro : "Regularizacion:Derecho",
                };
            }

            movement.Date = today;
            movement.CreatedBy = command.Actor!.Trim();
            movement.CreatedAt = now;
            movement.PostingKey = proposal.PostingKey;
            movement.SourceSystem = VacationMovementSource.Ibr;
            db.VacationMovements.Add(movement);
        }

        await db.SaveChangesAsync(cancellationToken);
        var assignmentsInserted = 0;
        foreach (var (vacationId, movement) in replacements)
        {
            var target = command.RequestTargets.Single(item => item.VacationId == vacationId);
            foreach (var allocation in target.Assignments)
            {
                db.VacationRequestAssignments.Add(new VacationRequestAssignment
                {
                    VacationId = vacationId,
                    MovementId = movement.Id,
                    Bag = allocation.Bag,
                    Period = allocation.Period,
                    Days = allocation.Days,
                    VinculoLaboralId = target.VinculoLaboralId,
                    EarningPeriodId = command.RightTargets.FirstOrDefault(right =>
                        string.Equals(right.Period, allocation.Period, StringComparison.OrdinalIgnoreCase))?.EarningPeriodId
                        ?? target.EarningPeriodId,
                    CreatedAt = now,
                });
                assignmentsInserted++;
            }
        }

        var closuresUpdated = 0;
        foreach (var proposal in simulation.ClosureProposals)
        {
            var closure = await db.VacationClosures.SingleOrDefaultAsync(item =>
                item.Id == proposal.ClosureId && item.EmployeeId == command.EmployeeId, cancellationToken)
                ?? throw new InvalidOperationException($"No se encontró el cierre {proposal.ClosureId} del colaborador.");
            var target = command.RightTargets.Single(item => item.ClosureId == proposal.ClosureId);
            if (!Same(closure.VinculoLaboralId, target.VinculoLaboralId)
                || !Same(closure.EarningPeriodId, target.EarningPeriodId)
                || !Same(closure.Period, proposal.Period))
                throw new InvalidOperationException($"La identidad del cierre {proposal.ClosureId} cambió.");
            closure.EarnedDays = proposal.EarnedDays;
            closure.RecognizedRights = proposal.EarnedDays;
            closure.ClosingBalance = proposal.ClosingBalance;
            closuresUpdated++;
        }

        await db.SaveChangesAsync(cancellationToken);
        await VacationOfficialLedgerProjection.SynchronizeAsync(
            db, [command.EmployeeId], today, clock, cancellationToken, throwOnBlocked: true);
        var postApplyAggregateTargets = command.AggregateTargets?.Select(item => item with
            { CurrentDays = item.TargetDays }).ToList();
        var postApplyRequestTargets = command.RequestTargets.Select(item =>
            replacements.TryGetValue(item.VacationId, out var replacement)
                ? item with { MovementId = replacement.Id }
                : item).ToList();
        var after = await simulator.SimulateAsync(db, command.EmployeeId, command.RightTargets,
            postApplyRequestTargets, postApplyAggregateTargets, cancellationToken);
        if (after.Status != "Correcto")
            throw new InvalidOperationException("La proyección posterior no supera las invariantes contables; se revierte la transacción. "
                + $"Estado={after.Status}; propuestas={after.MovementProposals.Count}; "
                + string.Join(" | ", after.ReviewReasons));

        await transaction.CommitAsync(cancellationToken);
        return new VacationLedgerRegularizationApplyResult("Aplicada", after,
            simulation.MovementProposals.Count, assignmentsInserted, closuresUpdated);
    }

    private static VacationMovement Copy(VacationMovement original) => new()
    {
        EmployeeId = original.EmployeeId, Type = original.Type, Bag = original.Bag, Period = original.Period,
        Date = original.Date, Days = original.Days, ReferenceType = original.ReferenceType,
        ReferenceId = original.ReferenceId, Reason = original.Reason, State = VacationMovementState.Vigente,
        EsAcumulada = original.EsAcumulada, VinculoLaboralId = original.VinculoLaboralId,
        EarningPeriodId = original.EarningPeriodId, SourceHash = original.SourceHash,
        OpeningRunId = original.OpeningRunId, Confidence = original.Confidence, ReviewState = original.ReviewState,
    };

    private static string? IdentityFor(VacationRegularizationMovementProposal proposal,
        VacationLedgerRegularizationApplyCommand command) => command.RightTargets.FirstOrDefault(item =>
        string.Equals(item.Period, proposal.Period, StringComparison.OrdinalIgnoreCase))?.VinculoLaboralId
        ?? command.AggregateTargets?.FirstOrDefault(item => string.Equals(item.Period, proposal.Period,
            StringComparison.OrdinalIgnoreCase))?.VinculoLaboralId;

    private static string? EarningPeriodFor(VacationRegularizationMovementProposal proposal,
        VacationLedgerRegularizationApplyCommand command) => command.RightTargets.FirstOrDefault(item =>
        string.Equals(item.Period, proposal.Period, StringComparison.OrdinalIgnoreCase))?.EarningPeriodId
        ?? command.AggregateTargets?.FirstOrDefault(item => string.Equals(item.Period, proposal.Period,
            StringComparison.OrdinalIgnoreCase))?.EarningPeriodId;

    private static bool Same(string? left, string? right) => string.Equals(left?.Trim(), right?.Trim(),
        StringComparison.OrdinalIgnoreCase);
}
