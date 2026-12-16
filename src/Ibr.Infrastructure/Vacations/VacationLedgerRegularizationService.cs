using Ibr.Application.Auth;
using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// RegularizaciÃ³n controlada del Ledger V2 reutilizando los motores existentes. En modo dry-run
/// calcula el plan; en modo apply relaja la revisiÃ³n de los perÃ­odos reevaluados como no-Baja,
/// registra las truncas actuales desde C3 (idempotente), reimputa por FIFO el goce mal atribuido
/// (reverso + nuevo goce, sin duplicar) y reproyecta C4. No toca MPAV ni fraccionamiento.
/// ActÃºa como orquestador: las operaciones individuales (compensaciÃ³n, ajuste, reasignaciÃ³n,
/// reverso) delegan en <see cref="VacationMovementService"/> y solo coordinan guard, transacciÃ³n y
/// reproyecciÃ³n; no replican la lÃ³gica contable de los motores.
/// </summary>
public sealed class VacationLedgerRegularizationService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    IImpersonationWriteGuard? writeGuard = null)
{
    private const string Actor = "RegularizaciÃ³n Ledger V2";
    private const decimal Tolerance = 0.005m;
    private readonly IImpersonationWriteGuard guard = writeGuard ?? VacationSystemWriteGuard.Instance;

    public sealed record EmployeePlan(
        int EmployeeId,
        string? VinculoLaboralId,
        string? CurrentPeriod,
        decimal GanadasC3,
        decimal TruncasC3,
        decimal ReconocidasMovimientos,
        decimal TruncasDelta,
        decimal Gozadas,
        decimal DerechoPendiente,
        decimal SaldoFuncional,
        decimal SaldoContable,
        decimal ReservasAprobadas,
        decimal Adelantos,
        decimal CompromisosPendientes,
        decimal PlanificacionesPendientes,
        decimal DisponibilidadNeta,
        string OriginalConfidence,
        string ProposedConfidence,
        string Reason,
        bool ReviewRelaxed,
        int FifoReassignments,
        IReadOnlyList<int> RequestsWithoutAttribution)
    {
        public IReadOnlyList<VacationConfidenceReevaluation.RequestAttribution> RequestAttributions { get; init; } = [];
        public IReadOnlyList<int> RequestsWithExcessiveAttribution { get; init; } = [];
        public IReadOnlyList<int> RequestsWithIncompleteIdentity { get; init; } = [];
    }

    public sealed record Plan(bool Applied, IReadOnlyList<EmployeePlan> Employees)
    {
        public decimal TotalTruncasDelta => decimal.Round(Employees.Sum(item => item.TruncasDelta), 4);
    }

    public async Task<Plan> RunAsync(
        IReadOnlyCollection<int> employeeIds,
        bool apply,
        CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.Where(id => id > 0).Distinct().OrderBy(id => id).ToList();
        var plans = new List<EmployeePlan>();
        foreach (var employeeId in ids)
        {
            plans.Add(await ProcessEmployeeAsync(employeeId, apply, cancellationToken));
        }

        return new Plan(apply, plans);
    }

    private async Task<EmployeePlan> ProcessEmployeeAsync(
        int employeeId,
        bool apply,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var today = clock.PeruToday();
        if (apply) await guard.EnsureCanWriteAsync(cancellationToken);

        var employee = await db.Employees.AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == employeeId, cancellationToken);
        if (employee?.HireDate is null)
            return EmptyPlan(employeeId, "Sin fecha de ingreso.");

        var c3 = await db.PeriodosApiBuk.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);
        if (c3.Count == 0)
            return EmptyPlan(employeeId, "Sin evidencia C3; queda fuera de la regularizaciÃ³n.");

        var ledger = await db.LedgerFinales
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .ToListAsync(cancellationToken);
        var movements = await db.VacationMovements
            .Where(row => row.EmployeeId == employeeId && row.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);

        var vinculo = ledger.Select(row => row.VinculoLaboralId)
                            .Concat(movements.Select(row => row.VinculoLaboralId))
                            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
                        ?? CesesClaves.VinculoLaboralId(employeeId, employee.HireDate.Value);

        var earned = c3.Where(row => !row.IsProportional && !row.Compensated).ToList();
        var proportional = c3.Where(row => row.IsProportional).OrderByDescending(row => row.PeriodStartDate).ToList();
        var ganadasC3 = Round(earned.Sum(row => row.EarnedDays));
        var currentPeriod = proportional.Count > 0
            ? Label(proportional[0].PeriodStartDate)
            : earned.Count > 0 ? Label(earned.Max(row => row.PeriodStartDate)) : null;

        // Buk es la autoridad del devengo actual. La trunca del perÃ­odo es la suma de toda la
        // evidencia proporcional C3 vigente para ese perÃ­odo, no un recÃ¡lculo de antigÃ¼edad.
        var truncasC3 = currentPeriod is null
            ? 0m
            : Round(proportional
                .Where(row => string.Equals(Label(row.PeriodStartDate), currentPeriod, StringComparison.Ordinal))
                .Sum(row => row.EarnedDays));

        // Reconocimiento y diferencia delegados a la regla compartida con la sincronizaciÃ³n Buk y
        // el cierre: acepta Type=Truncas y la apertura Ajuste+Opening:Truncas, netea reversos y
        // excluye anulados. La regularizaciÃ³n tolera vÃ­nculo nulo en evidencia histÃ³rica del
        // propio colaborador; la sincronizaciÃ³n exige identidad completa.
        var truncas = VacationBukTruncasPosting.Compute(
            movements,
            vinculo,
            currentPeriod ?? string.Empty,
            truncasC3,
            includeNullVinculo: true);
        var reconocidas = truncas.Recognized;
        var truncasDelta = truncas.Delta;

        var requests = await LoadRequestsAsync(db, employeeId, cancellationToken);
        // Solo se compara C3 contra C4 cuando ambos cubren el mismo alcance temporal. Sumar todos
        // los derechos histÃ³ricos de C3 y contrastarlos con una parte de C4 (por ejemplo, Erick
        // 6887: 288 dÃ­as C3 frente a 30 dÃ­as C4) no es evidencia de inconsistencia.
        var c3EarnedPeriods = earned.Select(row => Label(row.PeriodStartDate))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var c4Periods = ledger
            .Where(row => string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.Ordinal))
            .Select(row => row.Period)
            .Where(period => !string.IsNullOrWhiteSpace(period))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        decimal? ganadasC4 = c3EarnedPeriods.Count > 0 && c3EarnedPeriods.SetEquals(c4Periods)
            ? Round(ledger
                .Where(row => string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.Ordinal))
                .Sum(row => row.EarnedDays))
            : null;

        // Evidencia actual ambigua: grupos con identidad duplicada no se contabilizan.
        var ambiguousCurrent = c3
            .GroupBy(row => (row.PeriodStartDate, row.VacationDefinitionId, row.IsProportional, row.Compensated))
            .Any(group => group.Count() > 1);

        var evaluation = VacationConfidenceReevaluation.Evaluate(new VacationConfidenceReevaluation.Input(
            employeeId,
            today,
            vinculo,
            currentPeriod,
            ganadasC3,
            truncasC3,
            reconocidas,
            ganadasC4,
            HasC3: true,
            requests,
            RealInconsistency: ambiguousCurrent,
            OriginalConfidence: ledger.Select(row => row.Confidence).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "Baja"));

        if (evaluation.ProposedConfidence == VacationConfidenceReevaluation.Baja
            && evaluation.Reason == "Sin evidencia C3 suficiente para sustentar los derechos."
            && await HasValidPreAnnualTruncasEvidenceAsync(
                db, employee, today, vinculo, currentPeriod, earned, proportional, ledger, movements,
                truncasDelta, ambiguousCurrent, evaluation, cancellationToken))
        {
            evaluation = evaluation with
            {
                ProposedConfidence = VacationConfidenceReevaluation.Media,
                Reason = "Vínculo vigente antes del primer devengo anual; truncas proporcionales C3 completas y conciliadas.",
            };
        }

        var relaxReview = apply && evaluation.ProposedConfidence != VacationConfidenceReevaluation.Baja;

        // La validez del devengo actual es independiente de la confianza histÃ³rica: si C3 sustenta
        // la trunca del perÃ­odo y no hay ambigÃ¼edad de identidad actual, la diferencia se actualiza
        // aunque una discrepancia histÃ³rica C3/C4 mantenga la confianza en Baja. Una reducciÃ³n a
        // cero se reserva para revisiÃ³n (protecciÃ³n ante recortes no demostrados).
        var truncasEvidenceValid = currentPeriod is not null
                                   && !ambiguousCurrent
                                   && !(truncasC3 <= 0m && reconocidas > 0m);
        var canPostTruncas = apply && truncasEvidenceValid && Math.Abs(truncasDelta) > Tolerance;

        // FIFO: goce atribuido a un perÃ­odo posterior cuando existe derecho anterior elegible.
        var effective = await VacationEffectiveAssignments.LoadAsync(db, [employeeId], cancellationToken, goceOnly: true);
        var fifoActions = DetectFifo(earned, effective, movements);
        var canFifo = apply && evaluation.ProposedConfidence != VacationConfidenceReevaluation.Baja
                      && fifoActions.Count > 0;
        var fifoApplied = 0;

        if (relaxReview || canPostTruncas || canFifo)
        {
            // Unidad atÃ³mica por colaborador, reintentable: confianza + trunca + reproyecciÃ³n C4
            // en UNA transacciÃ³n dentro de la estrategia de ejecuciÃ³n del proveedor.
            var movementService = new VacationMovementService(dbContextFactory, VacationSystemWriteGuard.Instance, clock);
            var strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                foreach (var entry in db.ChangeTracker.Entries<VacationMovement>()
                             .Where(entry => entry.State == EntityState.Added && entry.Entity.EmployeeId == employeeId)
                             .ToList())
                    entry.State = EntityState.Detached;
                foreach (var entry in db.ChangeTracker.Entries<VacationRequestAssignment>()
                             .Where(entry => entry.State == EntityState.Added)
                             .ToList())
                    entry.State = EntityState.Detached;

                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                try
                {
                if (relaxReview)
                {
                    foreach (var row in ledger.Where(row =>
                                 string.Equals(row.Confidence, VacationOpeningReviewPolicy.LowConfidence, StringComparison.OrdinalIgnoreCase)))
                    {
                        row.Confidence = evaluation.ProposedConfidence;
                        row.CalculatedAt = clock.UtcStamp();
                    }

                    // Solo se libera la revisiÃ³n heredada por confianza de la apertura; una
                    // incidencia concreta conserva su estado de auditorÃ­a.
                    foreach (var movement in movements.Where(VacationOpeningReviewPolicy.IsInheritedOpeningReview))
                    {
                        movement.ReviewState = "Aprobado";
                    }
                }

                if (canPostTruncas)
                {
                    var postingKey = $"RegC3Trunca:{employeeId}:{vinculo}:{currentPeriod}:{truncasC3:0.####}";
                    var alreadyPosted = await db.VacationMovements
                        .AsNoTracking()
                        .AnyAsync(row => row.EmployeeId == employeeId
                                         && row.PostingKey == postingKey
                                         && row.State == VacationMovementState.Vigente, cancellationToken);
                    if (!alreadyPosted)
                    {
                        // ActualizaciÃ³n del derecho informado por Buk, con la misma regla de
                        // reconocimiento y la misma forma de asiento que la sincronizaciÃ³n.
                        db.VacationMovements.Add(VacationBukTruncasPosting.BuildAdjustment(
                            employeeId,
                            vinculo,
                            currentPeriod!,
                            truncasDelta,
                            today,
                            clock.UtcStamp(),
                            Actor,
                            "Truncas actuales C3 (regularizaciÃ³n)",
                            postingKey,
                            "Regulacion",
                            $"RegC3Trunca:{currentPeriod}:{truncasC3:0.####}"));
                    }
                }

                if (canFifo)
                {
                    foreach (var action in fifoActions)
                    {
                        var fixKey = $"RegFifo:{action.MovementId}:fix";
                        var alreadyFixed = await db.VacationMovements.AsNoTracking()
                            .AnyAsync(row => row.EmployeeId == employeeId && row.PostingKey == fixKey
                                             && row.State == VacationMovementState.Vigente, cancellationToken);
                        if (alreadyFixed) continue;

                        await movementService.ReemplazarGoceAsignadoInTransactionAsync(db, new VacationReplaceGoceInput(
                            action.MovementId,
                            ReversalPostingKey: $"RegFifo:{action.MovementId}:rev",
                            Reason: "ReimputaciÃ³n FIFO a perÃ­odo elegible anterior",
                            Actor: Actor,
                            Date: today,
                            Replacement: new VacationAssignedGoceInput(
                                employeeId,
                                action.VacationId,
                                today,
                                vinculo!,
                                action.TargetPeriod,
                                PostingKey: fixKey,
                                Days: action.Days,
                                Allocations: action.Allocations)), cancellationToken);
                        fifoApplied++;
                    }
                }

                await db.SaveChangesAsync(cancellationToken);
                await VacationOfficialLedgerProjection.SynchronizeAsync(
                    db, [employeeId], today, clock, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
            });
        }

        var legalRows = ledger
            .Where(row => string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.Ordinal)
                          || string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.Ordinal))
            .ToList();
        var saldoContable = Round(legalRows.Sum(row => row.PendingBalance));
        var adelantos = Round(legalRows.Sum(row => row.AdvancedDays));

        // Semántica contable única: el goce efectivo sale de movimientos/asignaciones vigentes,
        // la reserva restante del builder autoritativo y los planes pendientes no conciliados.
        var effectiveGoce = Round((await VacationEffectiveAssignments.LoadAsync(
            db, [employeeId], cancellationToken, goceOnly: true)).Sum(row => row.Days));
        var c4Taken = Round(legalRows.Sum(row => row.TakenDays));
        var goceNoReflejado = Round(Math.Max(0m, effectiveGoce - c4Taken));
        var reservasRestantes = Round((await VacationReservationBuilder.BuildAsync(
            db, [employeeId], today, cancellationToken: cancellationToken)).Sum(row => row.Days));
        var planificacionesPendientes = Round(await db.VacationPlans.AsNoTracking()
            .Where(plan => plan.EmployeeId == employeeId
                           && plan.DeletedAt == null
                           && plan.Estado == VacationPlanStatus.Pendiente
                           && plan.SolicitudId == null)
            .SumAsync(plan => (decimal?)plan.DiasPropuestos, cancellationToken) ?? 0m);

        var saldoContableProyectado = Round(saldoContable + truncasDelta - goceNoReflejado);
        var disponibilidadNeta = Round(
            saldoContableProyectado - reservasRestantes - planificacionesPendientes);

        return new EmployeePlan(
            employeeId,
            vinculo,
            currentPeriod,
            ganadasC3,
            truncasC3,
            reconocidas,
            truncasDelta,
            effectiveGoce,
            evaluation.DerechoPendiente,
            evaluation.SaldoFuncional,
            saldoContableProyectado,
            reservasRestantes,
            adelantos,
            reservasRestantes,
            planificacionesPendientes,
            disponibilidadNeta,
            evaluation.OriginalConfidence,
            evaluation.ProposedConfidence,
            evaluation.Reason,
            relaxReview,
            apply ? fifoApplied : fifoActions.Count,
            evaluation.RequestsWithoutAttribution)
        {
            RequestAttributions = evaluation.RequestAttributions,
            RequestsWithExcessiveAttribution = evaluation.RequestsWithExcessiveAttribution,
            RequestsWithIncompleteIdentity = evaluation.RequestsWithIncompleteIdentity,
        };
    }

    /// <summary>
    /// Registra una compensaciÃ³n histÃ³rica omitida mediante el motor de movimientos. La operaciÃ³n
    /// conserva bolsa/perÃ­odo/vÃ­nculo, motivo, evidencia, autor y fecha, es idempotente por
    /// OperationId y reproyecta C4 al finalizar. No modifica saldos directamente.
    /// </summary>
    public async Task<VacationMovementDto> RegistrarCompensacionAsync(
        VacationRegularizedCompensation input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Days <= 0m) throw new ArgumentOutOfRangeException(nameof(input.Days));
        if (string.IsNullOrWhiteSpace(input.Actor))
            throw new InvalidOperationException("La regularizaciÃ³n exige un usuario responsable.");

        await guard.EnsureCanWriteAsync(cancellationToken);
        var movementService = new VacationMovementService(dbContextFactory, guard, clock);
        var result = await movementService.RegistrarCompensacionAsync(new VacationCompensationInput(
            input.EmployeeId,
            input.Days,
            input.Bag,
            input.Date,
            input.Period,
            Reason: input.Reason,
            CreatedBy: input.Actor.Trim(),
            VinculoLaboralId: input.VinculoLaboralId,
            EarningPeriodId: input.EarningPeriodId,
            PostingKey: $"Regularizacion:Compensacion:{input.OperationId}",
            SourceSystem: VacationMovementSource.Ibr,
            SourceRecordKey: $"Regularizacion:Compensacion:{input.EvidenceReference}"), cancellationToken);
        await ReproyectarExpedienteAsync(input.EmployeeId, cancellationToken);
        return result;
    }

    /// <summary>Registra o corrige un derecho reconocido con un ajuste autorizado.</summary>
    public async Task<VacationMovementDto> RegistrarAjusteDerechoAsync(
        VacationRegularizedRightAdjustment input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Days == 0m) throw new ArgumentOutOfRangeException(nameof(input.Days));
        if (string.IsNullOrWhiteSpace(input.Actor))
            throw new InvalidOperationException("La regularizaciÃ³n exige un usuario responsable.");

        await guard.EnsureCanWriteAsync(cancellationToken);
        var movementService = new VacationMovementService(dbContextFactory, guard, clock);
        var result = await movementService.RegistrarAjusteGanadasAsync(new VacationGanadasAdjustmentInput(
            input.EmployeeId,
            input.Period,
            input.Days,
            input.Date,
            Reason: input.Reason,
            CreatedBy: input.Actor.Trim(),
            VinculoLaboralId: input.VinculoLaboralId,
            EarningPeriodId: input.EarningPeriodId,
            PostingKey: $"Regularizacion:Ajuste:{input.OperationId}",
            SourceSystem: VacationMovementSource.Ibr), cancellationToken);
        await ReproyectarExpedienteAsync(input.EmployeeId, cancellationToken);
        return result;
    }

    /// <summary>
    /// Reasigna el goce de una solicitud a otro perÃ­odo/bolsa elegible (por ejemplo Legales a
    /// Legales_Vencidas) conservando la solicitud de Buk. Reverso + nuevo goce sin duplicar consumo.
    /// </summary>
    public async Task<VacationMovementDto> ReasignarSolicitudAsync(
        int vacationId,
        VacationReassignmentInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await guard.EnsureCanWriteAsync(cancellationToken);
        var movementService = new VacationMovementService(dbContextFactory, guard, clock);
        var result = await movementService.ReasignarGoceAsync(vacationId, input, cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employeeId = await db.VacationRequests.AsNoTracking()
            .Where(request => request.VacationId == vacationId)
            .Select(request => (int?)request.EmployeeId)
            .FirstOrDefaultAsync(cancellationToken);
        if (employeeId is { } id)
            await ReproyectarExpedienteAsync(id, cancellationToken);
        return result;
    }

    /// <summary>Revierte un movimiento incorrecto (incluida una regularizaciÃ³n previa).</summary>
    public async Task<VacationMovementDto> RevertirMovimientoAsync(
        VacationReversalInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await guard.EnsureCanWriteAsync(cancellationToken);
        var movementService = new VacationMovementService(dbContextFactory, guard, clock);
        var result = await movementService.RegistrarReversoAsync(input, cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employeeId = await db.VacationMovements.AsNoTracking()
            .Where(movement => movement.Id == input.MovementId)
            .Select(movement => (int?)movement.EmployeeId)
            .FirstOrDefaultAsync(cancellationToken);
        if (employeeId is { } id)
            await ReproyectarExpedienteAsync(id, cancellationToken);
        return result;
    }

    /// <summary>Reproyecta el expediente contable individual (C4) sin alterar movimientos.</summary>
    public async Task ReproyectarExpedienteAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        if (employeeId <= 0) throw new ArgumentOutOfRangeException(nameof(employeeId));
        await guard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await VacationOfficialLedgerProjection.SynchronizeAsync(
            db, [employeeId], clock.PeruToday(), clock, cancellationToken);
    }

    internal static async Task<IReadOnlyList<VacationConfidenceReevaluation.RequestEvidence>> LoadRequestsAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken)
    {
        var requests = await db.VacationRequests.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId
                          && row.RequiereAuditoria != true
                          && (row.Status == "approved" || row.Status == "pre_approved"))
            .Select(row => new { row.VacationId, row.StartDate, row.EndDate, row.CalendarDays, row.Status })
            .ToListAsync(cancellationToken);
        if (requests.Count == 0) return [];

        // Una sola lectura de asignaciones efectivas para todas las solicitudes del empleado.
        // No se suman filas históricas ni se consulta la tabla por solicitud.
        var requestIds = requests.Select(row => row.VacationId).ToHashSet();
        var effective = (await VacationEffectiveAssignments.LoadAsync(db, [employeeId], cancellationToken))
            .Where(row => requestIds.Contains(row.VacationId))
            .GroupBy(row => row.VacationId)
            .ToDictionary(group => group.Key, group => group.ToList());

        return requests
            .Select(row =>
            {
                var rows = effective.GetValueOrDefault(row.VacationId) ?? [];
                var slices = rows
                    .GroupBy(item => (item.Bag, item.Period, item.EarningPeriodId, item.VinculoLaboralId))
                    .Select(group => new VacationConfidenceReevaluation.RequestAttributionSlice(
                        group.Key.Bag,
                        group.Key.Period,
                        group.Key.EarningPeriodId,
                        group.Key.VinculoLaboralId,
                        Round(group.Sum(item => item.Days))))
                    .ToList();
                var evidence = new VacationConfidenceReevaluation.RequestEvidence(
                    row.VacationId, row.StartDate, row.EndDate, row.CalendarDays,
                    Round(slices.Sum(item => item.Days)), row.Status ?? "approved")
                {
                    IdentityComplete = rows.Count == 0 || rows.All(item => item.IdentidadCompleta),
                    AttributionSlices = slices,
                };
                return evidence;
            })
            .ToList();
    }

    private sealed record FifoAction(
        int MovementId,
        int VacationId,
        string TargetPeriod,
        decimal Days,
        IReadOnlyList<VacationAssignedGoceAllocation> Allocations);

    private static IReadOnlyList<FifoAction> DetectFifo(
        IReadOnlyList<VacationApiBuk> earned,
        IReadOnlyList<VacationEffectiveAssignmentRow> effective,
        IReadOnlyList<VacationMovement> movements)
    {
        if (earned.Count == 0) return [];
        var earnedByPeriod = earned
            .GroupBy(row => Label(row.PeriodStartDate))
            .ToDictionary(group => group.Key, group => group.Sum(row => row.EarnedDays), StringComparer.OrdinalIgnoreCase);
        var earliest = earnedByPeriod
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key)
            .FirstOrDefault();
        if (earliest is null) return [];

        var usedInEarliest = effective
            .Where(row => string.Equals(row.Period, earliest, StringComparison.OrdinalIgnoreCase)
                          || string.Equals(row.EarningPeriodId, earliest, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Days);
        var available = Round(earnedByPeriod[earliest] - usedInEarliest);
        if (available <= Tolerance) return [];

        var actions = new List<FifoAction>();
        foreach (var movement in movements.Where(row => string.Equals(row.Type, VacationMovementType.Goce, StringComparison.Ordinal)
                                                        && row.ReversalOfMovementId is null
                                                        && row.Days < 0m))
        {
            var assignments = effective.Where(row => row.MovementId == movement.Id).ToList();
            if (assignments.Count == 0) continue;
            var alreadyEarliest = assignments.All(row =>
                string.Equals(row.Period, earliest, StringComparison.OrdinalIgnoreCase)
                || string.Equals(row.EarningPeriodId, earliest, StringComparison.OrdinalIgnoreCase));
            if (alreadyEarliest) continue;

            var days = Round(Math.Min(Math.Abs(movement.Days), available));
            if (days <= Tolerance) continue;

            var allocations = new List<VacationAssignedGoceAllocation>
            {
                new(VacationMovementBag.Legales, earliest, days),
            };
            var remainder = Round(Math.Abs(movement.Days) - days);
            if (remainder > 0m)
            {
                var later = assignments
                    .OrderByDescending(row => row.Period, StringComparer.Ordinal)
                    .First();
                allocations.Add(new VacationAssignedGoceAllocation(later.Bag, later.Period, remainder));
            }

            actions.Add(new FifoAction(movement.Id, movement.ReferenceId ?? 0, earliest, Math.Abs(movement.Days), allocations));
            available = Round(available - days);
            if (available <= Tolerance) break;
        }

        return actions;
    }

    private static async Task<bool> HasValidPreAnnualTruncasEvidenceAsync(
        IbrDbContext db,
        Employee employee,
        DateOnly today,
        string vinculo,
        string? currentPeriod,
        IReadOnlyList<VacationApiBuk> earned,
        IReadOnlyList<VacationApiBuk> proportional,
        IReadOnlyList<VacationLedgerFinal> ledger,
        IReadOnlyList<VacationMovement> movements,
        decimal truncasDelta,
        bool ambiguousCurrent,
        VacationConfidenceReevaluation.Result evaluation,
        CancellationToken cancellationToken)
    {
        if (employee.HireDate is not { } hireDate
            || today >= hireDate.AddYears(1)
            || earned.Count != 0
            || proportional.Count == 0
            || currentPeriod is null
            || Math.Abs(truncasDelta) > Tolerance
            || ambiguousCurrent
            || evaluation.RequestsWithoutAttribution.Count > 0
            || evaluation.RequestsWithExcessiveAttribution.Count > 0
            || evaluation.RequestsWithIncompleteIdentity.Count > 0)
            return false;

        var employeePeriods = await db.EmployeePeriods.AsNoTracking()
            .Where(row => row.EmployeeId == employee.EmployeeId)
            .ToListAsync(cancellationToken);
        IReadOnlyList<VacationLaborLink> links;
        try
        {
            links = VacationLaborLinkResolver.Resolve(
                employee.EmployeeId, employee.HireDate, employee.FechaCese, employeePeriods);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        var currentLink = VacationLaborLinkResolver.Current(links);
        var currentPeriodFromLink = currentLink is null
            ? null
            : VacationPeriodResolver.Resolve(today, currentLink.HireDate);
        if (currentLink is null
            || !currentLink.Contains(today)
            || !string.Equals(currentLink.VinculoLaboralId, vinculo, StringComparison.OrdinalIgnoreCase)
            || currentPeriodFromLink is null
            || !string.Equals(currentPeriodFromLink.Label, currentPeriod, StringComparison.OrdinalIgnoreCase))
            return false;

        if (ledger.Any(row =>
                (string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.Ordinal)
                 || string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.Ordinal))
                && row.EarnedDays > Tolerance))
            return false;

        if (movements.Any(row =>
                (string.Equals(row.Type, VacationMovementType.Devengo, StringComparison.Ordinal)
                 || string.Equals(row.Type, VacationMovementType.Ajuste, StringComparison.Ordinal))
                && !string.Equals(row.Bag, VacationMovementBag.Truncas, StringComparison.Ordinal)))
            return false;

        var proportionalForCurrentPeriod = proportional
            .Where(row => string.Equals(Label(row.PeriodStartDate), currentPeriod, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (proportionalForCurrentPeriod.Count == 0
            || proportionalForCurrentPeriod.Any(row => row.Compensated || row.EarnedDays <= 0m))
            return false;

        var latestQuery = await db.VacationConsolidationEvidences.AsNoTracking()
            .Where(row => row.EmployeeId == employee.EmployeeId
                          && row.VinculoLaboralId == currentLink.VinculoLaboralId
                          && row.EarningPeriodId == currentPeriod
                          && row.TrackingId == null)
            .OrderByDescending(row => row.QueriedAt)
            .ThenByDescending(row => row.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return latestQuery is not null
               && latestQuery.IsComplete
               && string.Equals(latestQuery.QueryResult, VacationConsolidationEvidenceResult.CompleteValid,
                   StringComparison.Ordinal)
               && !string.IsNullOrWhiteSpace(latestQuery.Fingerprint)
               && (latestQuery.Evaluation == VacationConsolidationEvidenceEvaluation.NoEvidence
                   || latestQuery.Evaluation == VacationConsolidationEvidenceEvaluation.Accepted);
    }

    private static EmployeePlan EmptyPlan(int employeeId, string reason) =>
        new(employeeId, null, null,
            0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m,
            "Baja", "Baja", reason, false, 0, []);

    private static string Label(DateOnly start) => $"{start.Year}-{start.Year + 1}";

    private static decimal Round(decimal value) =>
        decimal.Round(value, 4, MidpointRounding.AwayFromZero);
}

/// <summary>Compensaciï¿½n histï¿½rica omitida, justificada y auditable.</summary>
public sealed record VacationRegularizedCompensation(
    int EmployeeId,
    string VinculoLaboralId,
    string Period,
    string EarningPeriodId,
    string Bag,
    decimal Days,
    DateOnly Date,
    string Reason,
    string EvidenceReference,
    string Actor,
    string OperationId);

/// <summary>Ajuste autorizado de un derecho reconocido (positivo suma, negativo reduce).</summary>
public sealed record VacationRegularizedRightAdjustment(
    int EmployeeId,
    string VinculoLaboralId,
    string Period,
    string EarningPeriodId,
    decimal Days,
    DateOnly Date,
    string Reason,
    string Actor,
    string OperationId);
