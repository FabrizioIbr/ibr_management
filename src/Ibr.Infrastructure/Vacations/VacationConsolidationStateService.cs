using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ibr.Application.Auth;
using Ibr.Application.Buk;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ibr.Infrastructure.Vacations;

/// <summary>Persistencia y transiciones del ciclo; no publica movimientos por sí misma.</summary>
public sealed class VacationConsolidationStateService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    IVacationBukFeedCoordinator? feedCoordinator = null)
{
    public async Task EnsurePendingAsync(
        int employeeId, string vinculoLaboralId, string earningPeriodId, DateOnly anniversaryDate,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(employeeId, vinculoLaboralId, earningPeriodId);
        if (anniversaryDate > clock.PeruToday())
            throw new InvalidOperationException("No se crea seguimiento antes de alcanzar el aniversario del período.");
        await VacationSystemWriteGuard.Instance.EnsureCanWriteAsync(cancellationToken);
        await using var feedLease = feedCoordinator is null ? null : await feedCoordinator.EnterAsync(employeeId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        vinculoLaboralId = vinculoLaboralId.Trim();
        earningPeriodId = earningPeriodId.Trim();
        var row = await FindTrackingAsync(db, employeeId, vinculoLaboralId, earningPeriodId, cancellationToken);
        if (row is not null) return;
        var now = clock.UtcStamp();
        db.VacationConsolidationTrackings.Add(new VacationConsolidationTracking
        {
            EmployeeId = employeeId,
            VinculoLaboralId = vinculoLaboralId.Trim(),
            EarningPeriodId = earningPeriodId.Trim(),
            AnniversaryDate = anniversaryDate,
            Status = VacationConsolidationTrackingStatus.PendingEvidence,
            NextCheckAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Registra la respuesta realmente recibida; la evidencia histórica nunca se actualiza ni elimina.</summary>
    internal async Task RecordQueryAsync(
        IbrDbContext db,
        int employeeId,
        IReadOnlyList<BukEarnedVacation>? feed,
        string queryResult,
        bool isComplete,
        int? integrationRunId,
        string? errorDetail,
        CancellationToken cancellationToken = default,
        IReadOnlySet<long>? trackingIds = null,
        DateTime? queriedAt = null,
        Func<IbrDbContext, CancellationToken, Task>? preparePersistentFeed = null)
    {
        await VacationSystemWriteGuard.Instance.EnsureCanWriteAsync(cancellationToken);
        if (!VacationConsolidationEvidenceResult.All.Contains(queryResult, StringComparer.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(queryResult));

        var trackings = await db.VacationConsolidationTrackings
            .Where(row => row.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);
        if (trackingIds is not null)
            trackings = trackings.Where(row => trackingIds.Contains(row.Id)).ToList();
        if (trackings.Count == 0)
        {
            // C3 se sincroniza también para ingresos recientes que todavía no requieren
            // seguimiento de consolidación. No omitir el upsert cuando no hay tracking: el
            // feed persistido debe conservar el mismo corte que los movimientos V2.
            if (trackingIds is not null || preparePersistentFeed is null) return;
            var employee = await db.Employees.AsNoTracking()
                .SingleOrDefaultAsync(row => row.EmployeeId == employeeId, cancellationToken);
            if (employee?.HireDate is not { } hireDate) return;
            var periods = await db.EmployeePeriods.AsNoTracking()
                .Where(row => row.EmployeeId == employeeId).ToListAsync(cancellationToken);
            IReadOnlyList<VacationLaborLink> links;
            try { links = VacationLaborLinkResolver.Resolve(employee, periods); }
            catch (InvalidOperationException) { links = []; }
            var link = VacationLaborLinkResolver.Current(links);
            if (link is null) return;
            var laborPeriod = VacationPeriodResolver.Resolve(clock.PeruToday(), link.HireDate);
            if (laborPeriod is null) return;

            var untrackedObservedAt = queriedAt ?? clock.UtcStamp();
            var normalized = feed is null || feed.Count == 0 ? null : JsonSerializer.Serialize(feed);
            var fingerprint = normalized is null ? null
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
            var untrackedEvidence = new VacationConsolidationEvidence
            {
                EmployeeId = employeeId,
                VinculoLaboralId = link.VinculoLaboralId,
                EarningPeriodId = laborPeriod.Label,
                IntegrationRunId = integrationRunId,
                QueriedAt = untrackedObservedAt,
                QueryResult = queryResult,
                IsComplete = isComplete,
                NormalizedEvidenceJson = normalized,
                Fingerprint = fingerprint,
                Evaluation = !isComplete || queryResult == VacationConsolidationEvidenceResult.QueryError
                    ? VacationConsolidationEvidenceEvaluation.Error
                    : queryResult == VacationConsolidationEvidenceResult.Ambiguous
                        ? VacationConsolidationEvidenceEvaluation.Conflict
                        : VacationConsolidationEvidenceEvaluation.NoEvidence,
                Detail = errorDetail,
                TrackingId = null,
            };

            async Task PersistUntrackedAsync()
            {
                if (db.Entry(untrackedEvidence).State == EntityState.Added)
                    db.Entry(untrackedEvidence).State = EntityState.Detached;
                foreach (var entry in db.ChangeTracker.Entries<VacationApiBuk>()
                             .Where(candidate => candidate.Entity.EmployeeId == employeeId).ToList())
                    entry.State = EntityState.Detached;
                await preparePersistentFeed(db, cancellationToken);
                var exists = await db.VacationConsolidationEvidences.AsNoTracking().AnyAsync(row =>
                    row.EmployeeId == employeeId && row.VinculoLaboralId == link.VinculoLaboralId
                    && row.EarningPeriodId == laborPeriod.Label && row.TrackingId == null
                    && row.QueriedAt == untrackedObservedAt && row.QueryResult == queryResult
                    && row.IsComplete == isComplete && row.Fingerprint == fingerprint, cancellationToken);
                if (!exists) db.VacationConsolidationEvidences.Add(untrackedEvidence);
                await db.SaveChangesAsync(cancellationToken);
            }

            if (db.Database.CurrentTransaction is not null)
            {
                await PersistUntrackedAsync();
                return;
            }
            var untrackedStrategy = db.Database.CreateExecutionStrategy();
            await untrackedStrategy.ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                try
                {
                    await PersistUntrackedAsync();
                    await transaction.CommitAsync(cancellationToken);
                }
                catch
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    throw;
                }
            });
            return;
        }

        var definitions = await db.VacationDefinitions.AsNoTracking()
            .ToDictionaryAsync(row => row.DefinitionId, cancellationToken);
        var observedAt = queriedAt ?? clock.UtcStamp();
        var items = feed ?? [];
        var drafts = new List<EvidenceDraft>(trackings.Count);
        var mutations = new Dictionary<long, TrackingMutation>(trackings.Count);
        foreach (var tracking in trackings)
        {
            var period = new VacationLaborPeriod(
                tracking.AnniversaryDate,
                tracking.AnniversaryDate.AddYears(1).AddDays(-1),
                0,
                tracking.EarningPeriodId,
                IsFirst: false);
            var rows = NormalizeRelevantRows(items, period);
            var persistedRows = rows.Select(row => new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = row.VacationDefinitionId,
                PeriodStartDate = row.Start,
                PeriodEndDate = row.End,
                EarnedDays = row.EarnedDays,
                IsProportional = row.Proportional,
                Compensated = row.Compensated,
                EarnedAt = row.EarnedAtDate,
                ExpirationDate = row.Expiration,
            }).ToList();

            var evidenceResult = queryResult;
            var complete = isComplete;
            var evaluation = !isComplete || queryResult == VacationConsolidationEvidenceResult.QueryError
                ? VacationConsolidationEvidenceEvaluation.Error
                : VacationConsolidationEvidenceEvaluation.NoEvidence;
            decimal? effectiveDays = null;
            string? detail = errorDetail;
            if (queryResult == VacationConsolidationEvidenceResult.Ambiguous)
            {
                evaluation = VacationConsolidationEvidenceEvaluation.Conflict;
                detail ??= "El feed contiene identidades duplicadas o evidencia ambigua.";
            }
            else if (isComplete && queryResult is not VacationConsolidationEvidenceResult.Empty
                and not VacationConsolidationEvidenceResult.QueryError)
            {
                var assessed = VacationPeriodCloseV2.EvaluateTargetRightEvidence(period, definitions, persistedRows);
                if (assessed.Conflict is not null)
                {
                    evidenceResult = VacationConsolidationEvidenceResult.Ambiguous;
                    evaluation = VacationConsolidationEvidenceEvaluation.Conflict;
                    detail = assessed.Conflict;
                }
                else if (assessed.HasEvidence)
                {
                    effectiveDays = assessed.Target;
                    evaluation = VacationConsolidationEvidenceEvaluation.Accepted;
                    detail = null;
                    if (tracking.ClosureId is { } closureId)
                    {
                        var closure = await db.VacationClosures.AsNoTracking()
                            .FirstOrDefaultAsync(row => row.Id == closureId, cancellationToken);
                        if (closure is not null && closure.EarnedDays != assessed.Target)
                        {
                            evaluation = VacationConsolidationEvidenceEvaluation.Changed;
                            detail = $"El derecho observado ({assessed.Target:0.0000}) difiere del cierre ({closure.EarnedDays:0.0000}); requiere revisión manual.";
                        }
                    }
                }
                else
                {
                    evidenceResult = queryResult == VacationConsolidationEvidenceResult.Empty
                        ? VacationConsolidationEvidenceResult.Empty
                        : VacationConsolidationEvidenceResult.CompleteNotApplicable;
                }
            }

            var normalizedJson = rows.Count == 0 ? null : JsonSerializer.Serialize(rows);
            var fingerprint = normalizedJson is null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedJson)));
            drafts.Add(new EvidenceDraft(
                employeeId,
                tracking.VinculoLaboralId,
                tracking.EarningPeriodId,
                tracking.Id,
                integrationRunId,
                evidenceResult,
                complete,
                normalizedJson,
                effectiveDays,
                fingerprint,
                evaluation,
                detail));

            // La transición se calcula una sola vez sobre el estado persistido; se vuelve a
            // aplicar tras recargar el seguimiento en cada reintento (ver PersistEvidenceAsync).
            var targetStatus = tracking.Status;
            DateTime? nextCheckAt = tracking.NextCheckAt;
            DateOnly? validatedAt = tracking.ValidatedAt;
            if (evaluation == VacationConsolidationEvidenceEvaluation.Conflict)
            {
                targetStatus = VacationConsolidationTrackingStatus.EvidenceConflict;
                nextCheckAt = null;
            }
            else if (evaluation == VacationConsolidationEvidenceEvaluation.Changed
                     && tracking.ClosureId is not null
                     && tracking.Status is VacationConsolidationTrackingStatus.PendingEvidence
                         or VacationConsolidationTrackingStatus.PendingConvalidation
                         or VacationConsolidationTrackingStatus.Validated)
            {
                targetStatus = VacationConsolidationTrackingStatus.ReviewRequired;
                nextCheckAt = null;
            }
            else if (tracking.Status == VacationConsolidationTrackingStatus.PendingEvidence)
            {
                nextCheckAt = observedAt.AddDays(1);
            }
            else if (tracking.Status == VacationConsolidationTrackingStatus.PendingConvalidation
                     && tracking.ConvalidationDueDate is { } dueDate)
            {
                var originEvidence = tracking.AcceptedEvidenceId is { } acceptedId
                    ? await db.VacationConsolidationEvidences.AsNoTracking()
                        .FirstOrDefaultAsync(row => row.Id == acceptedId, cancellationToken)
                    : null;
                if (evaluation == VacationConsolidationEvidenceEvaluation.Changed)
                {
                    targetStatus = VacationConsolidationTrackingStatus.ReviewRequired;
                    nextCheckAt = null;
                }
                else if (evaluation == VacationConsolidationEvidenceEvaluation.Accepted
                         && originEvidence is not null
                         && observedAt > originEvidence.QueriedAt
                         && clock.PeruToday() >= dueDate)
                {
                    targetStatus = VacationConsolidationTrackingStatus.Validated;
                    validatedAt = clock.PeruToday();
                    nextCheckAt = null;
                }
                else
                {
                    nextCheckAt = clock.PeruToday() >= dueDate
                        ? LocalMidnightUtc(clock.PeruToday().AddDays(1))
                        : LocalMidnightUtc(dueDate);
                }
            }
            else if (tracking.Status is VacationConsolidationTrackingStatus.Validated
                     && evaluation == VacationConsolidationEvidenceEvaluation.Changed)
            {
                targetStatus = VacationConsolidationTrackingStatus.ReviewRequired;
                nextCheckAt = null;
            }

            mutations[tracking.Id] = new TrackingMutation(
                observedAt, tracking.AttemptCount + 1, observedAt, targetStatus, nextCheckAt, validatedAt);
        }

        // Con EnableRetryOnFailure activo, SaveChanges/consultas dentro de una transacción iniciada
        // por el usuario lanzan "does not support user-initiated transactions". La transacción
        // explícita debe ejecutarse completa dentro de la estrategia de ejecución del proveedor.
        if (db.Database.CurrentTransaction is not null)
        {
            // El llamador ya es dueño de la unidad transaccional y de sus reintentos: se participa
            // de ella sin abrir una transacción anidada. Si aporta el feed persistente, se reaplica
            // aquí para mantener C3 y evidencia en la misma unidad.
            if (preparePersistentFeed is not null)
                await preparePersistentFeed(db, cancellationToken);
            await PersistEvidenceAsync(db, trackings, drafts, mutations, observedAt, added: null, cancellationToken);
            return;
        }

        var readded = new List<VacationConsolidationEvidence>();
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            // Un reintento debe partir del estado persistido. Se descartan las entidades de
            // evidencia del intento anterior, se recargan los seguimientos (incluida su rowversion)
            // y se reaplica el upsert C3 completo desde el feed en memoria (sin nuevas llamadas HTTP).
            foreach (var previous in readded) db.Entry(previous).State = EntityState.Detached;
            readded.Clear();
            foreach (var tracking in trackings)
                await db.Entry(tracking).ReloadAsync(cancellationToken);
            if (preparePersistentFeed is not null)
                await preparePersistentFeed(db, cancellationToken);

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                // C3 + evidencia + seguimiento se confirman juntos en esta transacción.
                await PersistEvidenceAsync(db, trackings, drafts, mutations, observedAt, readded, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                catch
                {
                    // El commit pudo haberse completado pese al error de confirmación; el reintento
                    // verifica por clave lógica para no duplicar la evidencia.
                }

                throw;
            }
        });
    }

    /// <summary>
    /// Reaplica las transiciones del seguimiento y persiste las evidencias de forma idempotente.
    /// Primera pasada inserta (o reutiliza lo ya confirmado por un intento incierto); la segunda
    /// enlaza el cursor <c>LastEvaluatedEvidenceId</c> con la evidencia de esta operación lógica.
    /// </summary>
    private static async Task PersistEvidenceAsync(
        IbrDbContext db,
        IReadOnlyList<VacationConsolidationTracking> trackings,
        IReadOnlyList<EvidenceDraft> drafts,
        IReadOnlyDictionary<long, TrackingMutation> mutations,
        DateTime observedAt,
        List<VacationConsolidationEvidence>? added,
        CancellationToken cancellationToken)
    {
        foreach (var tracking in trackings)
        {
            if (!mutations.TryGetValue(tracking.Id, out var mutation)) continue;
            if (!string.Equals(tracking.Status, mutation.Status, StringComparison.Ordinal))
                VacationConsolidationLifecycle.Transition(tracking, mutation.Status);
            tracking.LastAttemptAt = mutation.LastAttemptAt;
            tracking.AttemptCount = mutation.AttemptCount;
            tracking.UpdatedAt = mutation.UpdatedAt;
            tracking.NextCheckAt = mutation.NextCheckAt;
            if (mutation.ValidatedAt is { } validatedAt) tracking.ValidatedAt = validatedAt;
        }

        // Idempotencia por operación lógica (empleado/período/instante/resultado/huella):
        // si un intento previo alcanzó a confirmar el commit, la evidencia ya existe y no se
        // duplica; si no existe, se inserta de nuevo. Consultas posteriores (otro QueriedAt o
        // huella) siguen registrándose con normalidad.
        var reused = new Dictionary<long, long>();
        foreach (var draft in drafts)
        {
            var existingId = await db.VacationConsolidationEvidences.AsNoTracking()
                .Where(row => row.TrackingId == draft.TrackingId
                              && row.QueriedAt == observedAt
                              && row.QueryResult == draft.QueryResult
                              && row.IsComplete == draft.IsComplete
                              && row.Evaluation == draft.Evaluation
                              && row.Fingerprint == draft.Fingerprint)
                .Select(row => (long?)row.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (existingId is { } id)
            {
                reused[draft.TrackingId] = id;
                continue;
            }

            var evidence = draft.ToEntity(observedAt);
            db.VacationConsolidationEvidences.Add(evidence);
            added?.Add(evidence);
        }

        await db.SaveChangesAsync(cancellationToken);

        var insertedIds = db.VacationConsolidationEvidences.Local
            .Where(row => row.TrackingId is not null)
            .GroupBy(row => row.TrackingId!.Value)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(row => row.Id).First().Id);
        foreach (var tracking in trackings)
        {
            if (reused.TryGetValue(tracking.Id, out var existing))
                tracking.LastEvaluatedEvidenceId = existing;
            else if (insertedIds.TryGetValue(tracking.Id, out var inserted))
                tracking.LastEvaluatedEvidenceId = inserted;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private sealed record EvidenceDraft(
        int EmployeeId,
        string VinculoLaboralId,
        string EarningPeriodId,
        long TrackingId,
        int? IntegrationRunId,
        string QueryResult,
        bool IsComplete,
        string? NormalizedEvidenceJson,
        decimal? EffectiveDaysObserved,
        string? Fingerprint,
        string Evaluation,
        string? Detail)
    {
        public VacationConsolidationEvidence ToEntity(DateTime observedAt) => new()
        {
            EmployeeId = EmployeeId,
            VinculoLaboralId = VinculoLaboralId,
            EarningPeriodId = EarningPeriodId,
            IntegrationRunId = IntegrationRunId,
            QueriedAt = observedAt,
            QueryResult = QueryResult,
            IsComplete = IsComplete,
            NormalizedEvidenceJson = NormalizedEvidenceJson,
            EffectiveDaysObserved = EffectiveDaysObserved,
            Fingerprint = Fingerprint,
            Evaluation = Evaluation,
            Detail = Detail,
            TrackingId = TrackingId,
        };
    }

    private sealed record TrackingMutation(
        DateTime LastAttemptAt,
        int AttemptCount,
        DateTime UpdatedAt,
        string Status,
        DateTime? NextCheckAt,
        DateOnly? ValidatedAt);

    internal async Task MarkConsolidatedAsync(
        IbrDbContext db, int employeeId, string vinculoLaboralId, string earningPeriodId,
        int closureId, DateOnly consolidatedAt, CancellationToken cancellationToken = default)
    {
        await VacationSystemWriteGuard.Instance.EnsureCanWriteAsync(cancellationToken);
        var tracking = await FindTrackingAsync(db, employeeId, vinculoLaboralId, earningPeriodId, cancellationToken);
        if (tracking is null || tracking.ClosureId is not null
            || tracking.Status != VacationConsolidationTrackingStatus.PendingEvidence) return;
        var accepted = await db.VacationConsolidationEvidences
            .Where(row => row.TrackingId == tracking.Id && row.Evaluation == VacationConsolidationEvidenceEvaluation.Accepted)
            .OrderByDescending(row => row.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (accepted is null)
            throw new InvalidOperationException("No se puede marcar consolidado sin evidencia aceptada persistida.");
        var closure = await db.VacationClosures.AsNoTracking()
            .FirstOrDefaultAsync(row => row.Id == closureId && row.EmployeeId == employeeId, cancellationToken)
            ?? throw new InvalidOperationException("El cierre no corresponde al colaborador.");
        if (accepted.EffectiveDaysObserved != closure.EarnedDays)
            throw new InvalidOperationException("La evidencia aceptada no coincide con el derecho contabilizado.");

        VacationConsolidationLifecycle.Transition(tracking, VacationConsolidationTrackingStatus.PendingConvalidation);
        tracking.ClosureId = closureId;
        tracking.ConsolidatedAt = consolidatedAt;
        // AnniversaryDate identifies the start of the EarningPeriodId. The anniversary that
        // generated its earned right is one year later; D+2 is measured from that business date.
        tracking.ConvalidationDueDate = VacationConsolidationLifecycle.ConvalidationDueDate(
            tracking.AnniversaryDate.AddYears(1), consolidatedAt);
        tracking.AcceptedEvidenceId = accepted.Id;
        tracking.LastEvaluatedEvidenceId = accepted.Id;
        tracking.NextCheckAt = LocalMidnightUtc(tracking.ConvalidationDueDate.Value);
        tracking.UpdatedAt = clock.UtcStamp();
        await db.SaveChangesAsync(cancellationToken);
    }

    internal async Task MarkClosedPeriodsAsync(
        IbrDbContext db, int employeeId, IReadOnlyCollection<string> periods,
        DateOnly consolidatedAt, CancellationToken cancellationToken = default)
    {
        if (periods.Count == 0) return;
        var closures = await db.VacationClosures
            .Where(row => row.EmployeeId == employeeId && periods.Contains(row.Period!))
            .ToListAsync(cancellationToken);
        foreach (var closure in closures.OrderBy(row => row.Id))
        {
            if (closure.VinculoLaboralId is null || closure.EarningPeriodId is null) continue;
            var actualConsolidatedAt = closure.ClosedAt == default
                ? consolidatedAt
                : DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
                    DateTime.SpecifyKind(closure.ClosedAt, DateTimeKind.Utc),
                    TimeZoneInfo.FindSystemTimeZoneById("America/Lima")));
            await MarkConsolidatedAsync(db, employeeId, closure.VinculoLaboralId,
                closure.EarningPeriodId, closure.Id, actualConsolidatedAt, cancellationToken);
        }
    }

    private static async Task<VacationConsolidationTracking?> FindTrackingAsync(
        IbrDbContext db, int employeeId, string vinculo, string period, CancellationToken cancellationToken) =>
        await db.VacationConsolidationTrackings.FirstOrDefaultAsync(row => row.EmployeeId == employeeId
            && row.VinculoLaboralId == vinculo && row.EarningPeriodId == period, cancellationToken);

    private static void ValidateIdentity(int employeeId, string vinculo, string period)
    {
        if (employeeId <= 0 || string.IsNullOrWhiteSpace(vinculo) || string.IsNullOrWhiteSpace(period))
            throw new ArgumentException("El seguimiento requiere EmployeeID, vínculo y período de devengo.");
    }

    private static DateTime LocalMidnightUtc(DateOnly date)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(local, TimeZoneInfo.FindSystemTimeZoneById("America/Lima"));
    }

    private sealed record NormalizedRow(int? VacationDefinitionId, string PeriodStartDate, string? PeriodEndDate,
        decimal EarnedDays, bool Proportional, bool Compensated, string? EarnedAt, string? ExpirationDate)
    {
        public DateOnly Start => DateOnly.ParseExact(PeriodStartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        public DateOnly? End => PeriodEndDate is null ? null : DateOnly.ParseExact(PeriodEndDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        public DateOnly? EarnedAtDate => EarnedAt is null ? null : DateOnly.ParseExact(EarnedAt, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        public DateOnly? Expiration => ExpirationDate is null ? null : DateOnly.ParseExact(ExpirationDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static List<NormalizedRow> NormalizeRelevantRows(IReadOnlyList<BukEarnedVacation> feed, VacationLaborPeriod period) =>
        feed.Select(item =>
            {
                if (!DateOnly.TryParse(item.PeriodStartDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)) return null;
                DateOnly? end = start.AddYears(1).AddDays(-1);
                DateOnly? earned = DateOnly.TryParse(item.EarnedAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var earnedDate) ? earnedDate : null;
                DateOnly? expires = DateOnly.TryParse(item.ExpirationDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiration) ? expiration : null;
                return new NormalizedRow(item.VacationDefinitionId, start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    end.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), item.EarnedDays,
                    item.Proportional ?? false, item.Compensated ?? false,
                    earned?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    expires?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            })
            .Where(row => row is not null && row.Start >= period.Start.AddDays(-1) && row.Start <= period.Start.AddDays(1))
            .Cast<NormalizedRow>()
            .OrderBy(row => row.PeriodStartDate, StringComparer.Ordinal)
            .ThenBy(row => row.VacationDefinitionId)
            .ThenBy(row => row.Proportional)
            .ThenBy(row => row.Compensated)
            .ThenBy(row => row.EarnedDays)
            .ThenBy(row => row.EarnedAt, StringComparer.Ordinal)
            .ThenBy(row => row.ExpirationDate, StringComparer.Ordinal)
            .ToList();
}
