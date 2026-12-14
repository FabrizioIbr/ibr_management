using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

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
            || string.IsNullOrWhiteSpace(command.Actor)
            || (command.AuditRightAdjustment && command.RightTargets.Count > 0 && (string.IsNullOrWhiteSpace(command.EvidenceReference)
                || string.IsNullOrWhiteSpace(command.Justification))))
            throw new InvalidOperationException("La persistencia exige aprobación explícita del candidato, huella revisada y actor.");
        if (command.ApprovedSimulationKey!.Length != 64
            || command.ApprovedSimulationKey.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidOperationException("La huella aprobada debe ser el SHA-256 completo de la simulación.");
        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken);
        await AcquireEmployeeLockAsync(db, command.EmployeeId, cancellationToken);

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

        await VerifyBukEvidenceAsync(db, command.EmployeeId, command.RightTargets, cancellationToken);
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
                    Reason = proposal.Kind == "AjusteDerecho" && command.AuditRightAdjustment
                        ? Truncate($"Regularización de derecho. Evidencia: {command.EvidenceReference?.Trim()}. Motivo: {command.Justification?.Trim()}. Simulación: {simulation.SimulationKey}", 500)
                        : $"Regularización aprobada {simulation.SimulationKey}",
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
        if (command.AuditRightAdjustment && command.RightTargets.Count > 0)
        {
            var rightKeys = simulation.MovementProposals.Where(item => item.Kind == "AjusteDerecho")
                .Select(item => item.PostingKey).ToArray();
            var rightMovements = await db.VacationMovements
                .Where(item => item.EmployeeId == command.EmployeeId && rightKeys.Contains(item.PostingKey!))
                .ToListAsync(cancellationToken);
            foreach (var movement in rightMovements)
            {
                db.HistoricalIncorporationAudits.Add(new HistoricalIncorporationAudit
                {
                    Action = "REG_DERECHO_PENDIENTE", Actor = command.Actor!.Trim(), Tipo = "DERECHO",
                    SourceRecordKey = $"Regularizacion:Derecho:{movement.PostingKey}",
                    EmployeeId = command.EmployeeId, Period = movement.Period ?? string.Empty,
                    Days = movement.Days, MovementId = movement.Id,
                    Detail = $"Evidencia: {command.EvidenceReference!.Trim()}. JustificaciÃ³n: {command.Justification!.Trim()}. SimulaciÃ³n: {simulation.SimulationKey}",
                    Date = now,
                });
            }
            await db.SaveChangesAsync(cancellationToken);
        }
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

    private static string Truncate(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength];

    private static async Task VerifyBukEvidenceAsync(
        IbrDbContext db, int employeeId, IReadOnlyList<VacationRegularizationRightTarget> targets,
        CancellationToken cancellationToken)
    {
        var employee = await db.Employees.AsNoTracking().Where(row => row.EmployeeId == employeeId)
            .Select(row => new { row.HireDate, row.FechaCese }).SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("El colaborador ya no está disponible.");
        var employeePeriods = await db.EmployeePeriods.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId).ToListAsync(cancellationToken);
        var links = VacationLaborLinkResolver.Resolve(employeeId, employee.HireDate, employee.FechaCese, employeePeriods);
        var allBukRows = await db.PeriodosApiBuk.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId)
            .OrderBy(row => row.Id)
            .Select(row => new { row.Id, row.VacationDefinitionId, row.IsProportional,
                row.PeriodStartDate, row.PeriodEndDate, row.EarnedDays, row.Compensated, row.SyncedAt })
            .ToListAsync(cancellationToken);
        var allDefinitionIds = allBukRows.Where(row => row.VacationDefinitionId.HasValue)
            .Select(row => row.VacationDefinitionId!.Value).Distinct().ToArray();
        var allDefinitions = allDefinitionIds.Length == 0 ? new Dictionary<int, VacationDefinition>()
            : await db.VacationDefinitions.AsNoTracking()
                .Where(row => allDefinitionIds.Contains(row.DefinitionId))
                .ToDictionaryAsync(row => row.DefinitionId, cancellationToken);

        foreach (var target in targets.Where(item => !string.IsNullOrWhiteSpace(item.BukEvidenceKey)))
        {
            if (!string.Equals(target.Period, target.EarningPeriodId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("El período contable y el período de devengo dejaron de coincidir.");
            var targetLink = links.SingleOrDefault(link => string.Equals(link.VinculoLaboralId,
                target.VinculoLaboralId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("El vínculo laboral dejó de existir durante la confirmación.");
            _ = VacationBukPeriodResolver.ResolveContractPeriod(targetLink, target.EarningPeriodId)
                ?? throw new InvalidOperationException("El período de devengo dejó de corresponder al vínculo.");
            var evidence = allBukRows.Where(row => VacationBukPeriodResolver.IsAnnualLegal(
                    row.VacationDefinitionId, row.IsProportional, row.Compensated, row.EarnedDays, allDefinitions)
                && VacationBukPeriodResolver.FindMatches(row.PeriodStartDate, row.PeriodEndDate, links,
                    target.VinculoLaboralId, target.EarningPeriodId).Count == 1).ToList();
            var fingerprint = string.Join(';', evidence.Select(row =>
                $"{row.Id}:{row.VacationDefinitionId}:{row.IsProportional}:{row.PeriodStartDate:yyyy-MM-dd}:{row.PeriodEndDate:yyyy-MM-dd}:{row.EarnedDays:0.####}:{row.Compensated}:{row.SyncedAt.Ticks}"));
            if (evidence.Count == 0 || !string.Equals(fingerprint, target.BukEvidenceKey, StringComparison.Ordinal)
                || Math.Abs(evidence.Sum(row => row.EarnedDays) - target.EarnedDays) > 0.005m)
                throw new InvalidOperationException("La evidencia de devengo Buk cambió durante la confirmación; vuelve a simular.");
            var evidenceLinks = evidence.Select(_ => targetLink.VinculoLaboralId)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (evidenceLinks.Count != 1 || !string.Equals(evidenceLinks[0], target.VinculoLaboralId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("El vínculo laboral cambió o dejó de ser inequívoco durante la confirmación.");
        }
    }

    private static async Task AcquireEmployeeLockAsync(
        IbrDbContext db, int employeeId, CancellationToken cancellationToken)
    {
        if (!db.Database.IsSqlServer()) return;
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("La regularización requiere una transacción activa.");
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DECLARE @result INT; EXEC @result = sp_getapplock @Resource=@resource, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=30000; SELECT @result;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@resource";
        parameter.Value = $"Remuneraciones:Vacaciones:Regularizacion:{employeeId}";
        command.Parameters.Add(parameter);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        if (result is null || result == DBNull.Value || Convert.ToInt32(result) < 0)
            throw new InvalidOperationException("El expediente está siendo regularizado. Vuelve a simular la operación.");
    }
}
