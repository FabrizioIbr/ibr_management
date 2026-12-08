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
        IReadOnlySet<long>? trackingIds = null)
    {
        await VacationSystemWriteGuard.Instance.EnsureCanWriteAsync(cancellationToken);
        if (!VacationConsolidationEvidenceResult.All.Contains(queryResult, StringComparer.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(queryResult));

        var trackings = await db.VacationConsolidationTrackings
            .Where(row => row.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);
        if (trackingIds is not null)
            trackings = trackings.Where(row => trackingIds.Contains(row.Id)).ToList();
        if (trackings.Count == 0) return;

        var definitions = await db.VacationDefinitions.AsNoTracking()
            .ToDictionaryAsync(row => row.DefinitionId, cancellationToken);
        var observedAt = clock.UtcStamp();
        var items = feed ?? [];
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
            var evidence = new VacationConsolidationEvidence
            {
                EmployeeId = employeeId,
                VinculoLaboralId = tracking.VinculoLaboralId,
                EarningPeriodId = tracking.EarningPeriodId,
                IntegrationRunId = integrationRunId,
                QueriedAt = observedAt,
                QueryResult = evidenceResult,
                IsComplete = complete,
                NormalizedEvidenceJson = normalizedJson,
                EffectiveDaysObserved = effectiveDays,
                Fingerprint = fingerprint,
                Evaluation = evaluation,
                Detail = detail,
                TrackingId = tracking.Id,
            };
            db.VacationConsolidationEvidences.Add(evidence);
            tracking.LastAttemptAt = observedAt;
            tracking.AttemptCount++;
            tracking.UpdatedAt = observedAt;

            if (evaluation == VacationConsolidationEvidenceEvaluation.Conflict)
            {
                VacationConsolidationLifecycle.Transition(tracking, VacationConsolidationTrackingStatus.EvidenceConflict);
                tracking.NextCheckAt = null;
            }
            else if (evaluation == VacationConsolidationEvidenceEvaluation.Changed
                     && tracking.ClosureId is not null
                     && tracking.Status is VacationConsolidationTrackingStatus.PendingEvidence
                         or VacationConsolidationTrackingStatus.PendingConvalidation
                         or VacationConsolidationTrackingStatus.Validated)
            {
                VacationConsolidationLifecycle.Transition(tracking, VacationConsolidationTrackingStatus.ReviewRequired);
                tracking.NextCheckAt = null;
            }
            else if (tracking.Status == VacationConsolidationTrackingStatus.PendingEvidence)
            {
                tracking.NextCheckAt = observedAt.AddDays(1);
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
                    VacationConsolidationLifecycle.Transition(tracking, VacationConsolidationTrackingStatus.ReviewRequired);
                    tracking.NextCheckAt = null;
                }
                else if (evaluation == VacationConsolidationEvidenceEvaluation.Accepted
                         && originEvidence is not null
                         && observedAt > originEvidence.QueriedAt
                         && clock.PeruToday() >= dueDate)
                {
                    VacationConsolidationLifecycle.Transition(tracking, VacationConsolidationTrackingStatus.Validated);
                    tracking.ValidatedAt = clock.PeruToday();
                    tracking.NextCheckAt = null;
                }
                else
                {
                    tracking.NextCheckAt = clock.PeruToday() >= dueDate
                        ? LocalMidnightUtc(clock.PeruToday().AddDays(1))
                        : LocalMidnightUtc(dueDate);
                }
            }
            else if (tracking.Status is VacationConsolidationTrackingStatus.Validated
                     && evaluation == VacationConsolidationEvidenceEvaluation.Changed)
            {
                VacationConsolidationLifecycle.Transition(tracking, VacationConsolidationTrackingStatus.ReviewRequired);
                tracking.NextCheckAt = null;
            }
            tracking.LastEvaluatedEvidenceId = evidence.Id == 0 ? null : evidence.Id;
        }

        IDbContextTransaction? ownedTransaction = null;
        if (db.Database.CurrentTransaction is null)
            ownedTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            // EF asigna la identidad al guardar; segunda pasada para la FK al último snapshot.
            foreach (var tracking in trackings)
            {
                var last = db.VacationConsolidationEvidences.Local
                    .Where(row => row.TrackingId == tracking.Id)
                    .OrderByDescending(row => row.Id).FirstOrDefault();
                if (last is not null) tracking.LastEvaluatedEvidenceId = last.Id;
            }
            await db.SaveChangesAsync(cancellationToken);
            if (ownedTransaction is not null) await ownedTransaction.CommitAsync(cancellationToken);
        }
        catch
        {
            if (ownedTransaction is not null) await ownedTransaction.RollbackAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            if (ownedTransaction is not null) await ownedTransaction.DisposeAsync();
        }
    }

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
