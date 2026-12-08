using System.Collections.Concurrent;
using System.Data;
using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Persistencia explÃ­cita de la polÃ­tica 7-8-15. La lectura nunca adopta una polÃ­tica y la
/// escritura solo occurre mediante <see cref="AdoptAsync"/>, con guard, transacciÃ³n y bloqueo
/// de la clave funcional.
/// </summary>
public sealed class VacationFractionationPolicyService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IImpersonationWriteGuard writeGuard,
    TimeProvider clock,
    IExpiredDaysPolicyService? expiredDaysPolicy = null)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new();
    private readonly VacationFractionationService _fractionationService =
        new(dbContextFactory, clock, expiredDaysPolicy);

    public async Task<IReadOnlyList<VacationFractionationPersistedPolicy>> GetForEmployeesAsync(
        IReadOnlyCollection<int> employeeIds,
        CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return [];

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.VacationFractionationPolicies
            .AsNoTracking()
            .Where(policy => ids.Contains(policy.EmployeeId))
            .ToListAsync(cancellationToken);
        return rows.Select(Map).ToList();
    }

    public async Task<VacationFractionationPersistedPolicy?> GetAsync(
        int employeeId,
        string vinculoLaboralId,
        string earningPeriodId,
        CancellationToken cancellationToken = default)
    {
        if (employeeId <= 0 || string.IsNullOrWhiteSpace(vinculoLaboralId)
            || string.IsNullOrWhiteSpace(earningPeriodId))
        {
            return null;
        }

        var vinculo = vinculoLaboralId.Trim();
        var earning = earningPeriodId.Trim();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.VacationFractionationPolicies
            .AsNoTracking()
            .Where(policy => policy.EmployeeId == employeeId
                             && policy.VinculoLaboralId == vinculo
                             && policy.EarningPeriodId == earning)
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : Map(row);
    }

    /// <summary>
    /// Adopta 7-8-15 solo para cierres existentes cuya política calculada por el motor sea elegible.
    /// No infiere excepciones, no reemplaza políticas y cada escritura vuelve a pasar por AdoptAsync.
    /// </summary>
    public async Task<IReadOnlyList<VacationFractionationAutomaticAdoptionResult>>
        AdoptNewlyConsolidatedPeriodsAsync(
            int employeeId,
            IReadOnlyCollection<string> earningPeriodIds,
            CancellationToken cancellationToken = default)
    {
        var requested = earningPeriodIds.Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (employeeId <= 0 || requested.Count == 0) return [];

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var closed = await db.VacationClosures.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.EarningPeriodId != null)
            .Select(row => new { row.VinculoLaboralId, row.EarningPeriodId })
            .ToListAsync(cancellationToken);
        var closedKeys = closed.Where(row => requested.Contains(row.EarningPeriodId!))
            .Select(row => $"{row.VinculoLaboralId?.Trim()}|{row.EarningPeriodId!.Trim()}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var diagnostics = await _fractionationService.BuildAsync(db, [employeeId], clock.PeruToday(),
            includePersistedMetadata: true, cancellationToken: cancellationToken);
        var outcomes = new List<VacationFractionationAutomaticAdoptionResult>();
        foreach (var diagnostic in diagnostics.Where(row => requested.Contains(row.EarningPeriodId)))
        {
            if (!closedKeys.Contains($"{diagnostic.VinculoLaboralId}|{diagnostic.EarningPeriodId}")) continue;
            if (diagnostic.IsPolicyPersisted)
            {
                var conflicts = diagnostic.Issues.Where(issue => issue.Type is
                        VacationFractionationIssueType.IdentityAmbiguous
                        or VacationFractionationIssueType.NegativeBalance
                        or VacationFractionationIssueType.SpecialEntitlement
                        or VacationFractionationIssueType.ReservationConflict
                        or VacationFractionationIssueType.PostAdoptionConflict
                        or VacationFractionationIssueType.PersistedPolicyConflict
                        or VacationFractionationIssueType.InsufficientEvidence)
                    .Select(issue => issue.Detail).ToList();
                outcomes.Add(conflicts.Count == 0
                    ? new(diagnostic.EarningPeriodId, "YaAdoptada", "Política revalidada y compatible; se conserva sin cambios.")
                    : new(diagnostic.EarningPeriodId, "Revision",
                        "Política conservada; requiere revisión de compatibilidad. " + string.Join(" | ", conflicts)));
                continue;
            }
            var canAdopt = VacationFractionationAdoptionRules.CanAdopt(
                diagnostic, VacationFractionationPolicy.FixedFlexible7815, null, out var rejection);
            if (diagnostic.FunctionalState != VacationFractionationFunctionalState.Consolidated
                || diagnostic.Policy != VacationFractionationPolicy.FixedFlexible7815 || !canAdopt)
            {
                outcomes.Add(new(diagnostic.EarningPeriodId, "Revision", string.IsNullOrEmpty(rejection)
                    ? "El diagnóstico no habilita una adopción automática 7-8-15."
                    : rejection));
                continue;
            }

            try
            {
                var adoption = await AdoptAsync(new VacationFractionationPolicyAdoptionRequest(
                    employeeId, diagnostic.VinculoLaboralId, diagnostic.EarningPeriodId,
                    VacationFractionationPolicy.FixedFlexible7815, "7-8-15-auto-v1", null,
                    "Adopción automática posterior a consolidación; elegibilidad revalidada por Ledger V2.",
                    VacationFractionationPolicyOrigin.Inferred, null, null), cancellationToken);
                outcomes.Add(new(diagnostic.EarningPeriodId, adoption.Status.ToString(),
                    "La política 7-8-15 pasó la revalidación transaccional."));
            }
            catch (VacationFractionationAdoptionRejectedException exception)
            {
                outcomes.Add(new(diagnostic.EarningPeriodId, "Revision", exception.Message));
            }
            catch (VacationFractionationAdoptionConflictException exception)
            {
                outcomes.Add(new(diagnostic.EarningPeriodId, "Conflicto", exception.Message));
            }
        }
        return outcomes;
    }

    public async Task<VacationFractionationPolicyAdoptionResult> AdoptAsync(
        VacationFractionationPolicyAdoptionRequest request,
        CancellationToken cancellationToken = default)
    {
        Validate(request);
        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        var now = clock.UtcStamp();
        var vinculo = request.VinculoLaboralId.Trim();
        var earning = request.EarningPeriodId.Trim();
        var policyText = VacationFractionationPersistenceMap.PolicyToDb(request.Policy);
        var reason = request.Reason.Trim();
        var version = request.PolicyVersion.Trim();
        var origin = request.Origin.Trim();

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var gateKey = $"{request.EmployeeId}|{vinculo.ToUpperInvariant()}|{earning.ToUpperInvariant()}";
        var gate = Gates.GetOrAdd(gateKey, _ => new SemaphoreSlim(1, 1));
        var useLocalGate = !db.Database.IsSqlServer();
        if (useLocalGate) await gate.WaitAsync(cancellationToken);
        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken);

            var asOf = clock.PeruToday();
            await VacationFractionationConcurrencyLocks.LockForEligibilityAsync(
                db, request.EmployeeId, vinculo, earning, asOf, cancellationToken);
            var existing = await db.VacationFractionationPolicies
                .FirstOrDefaultAsync(policy => policy.EmployeeId == request.EmployeeId
                                               && policy.VinculoLaboralId == vinculo
                                               && policy.EarningPeriodId == earning,
                    cancellationToken);
            if (existing is not null)
            {
                if (IsSame(existing, policyText, version, request.SpecialEntitlement, reason, origin,
                        request.ResponsibleEmployeeId, request.ResponsibleEmail))
                {
                    await transaction.CommitAsync(cancellationToken);
                    return new VacationFractionationPolicyAdoptionResult(
                        VacationFractionationPolicyAdoptionStatus.AlreadyAdopted, Map(existing));
                }

                throw new VacationFractionationAdoptionConflictException(
                    "Ya existe una política adoptada distinta; la adopción no la reemplaza automáticamente.");
            }

            var expiredPolicy = await VacationFractionationConcurrencyLocks.GetExpiredPolicyAsync(
                db, asOf, cancellationToken);
            var diagnostics = await _fractionationService.BuildAsync(
                db, [request.EmployeeId], asOf,
                includePersistedMetadata: true,
                cancellationToken: cancellationToken,
                expiredPolicyOverride: expiredPolicy);
            var diagnostic = diagnostics.SingleOrDefault(row =>
                string.Equals(row.VinculoLaboralId, vinculo, StringComparison.OrdinalIgnoreCase)
                && string.Equals(row.EarningPeriodId, earning, StringComparison.OrdinalIgnoreCase));
            if (diagnostic is null)
                throw new VacationFractionationAdoptionRejectedException(
                    "No existe un diagnÃ³stico actual para la identidad laboral y perÃ­odo solicitados.");
            if (!VacationFractionationAdoptionRules.CanAdopt(
                    diagnostic, request.Policy, request.SpecialEntitlement, out var rejection))
                throw new VacationFractionationAdoptionRejectedException(rejection);

            existing = new VacationFractionationPolicyRecord
                {
                    EmployeeId = request.EmployeeId,
                    VinculoLaboralId = vinculo,
                    EarningPeriodId = earning,
                    Policy = policyText,
                    PolicyVersion = version,
                    SpecialEntitlement = request.SpecialEntitlement,
                    AdoptedAt = now,
                    Reason = reason,
                    Origin = origin,
                    ResponsibleEmployeeId = request.ResponsibleEmployeeId,
                    ResponsibleEmail = NormalizeEmail(request.ResponsibleEmail),
                    CreatedAt = now
                };
            db.VacationFractionationPolicies.Add(existing);

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new VacationFractionationPolicyAdoptionResult(
                VacationFractionationPolicyAdoptionStatus.Created, Map(existing));
            });
        }
        finally
        {
            if (useLocalGate) gate.Release();
        }
    }

    private static void Validate(VacationFractionationPolicyAdoptionRequest request)
    {
        if (request.EmployeeId <= 0)
            throw new ArgumentException("EmployeeID es obligatorio.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.VinculoLaboralId))
            throw new ArgumentException("VinculoLaboralId es obligatorio.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.EarningPeriodId))
            throw new ArgumentException("EarningPeriodId es obligatorio.", nameof(request));
        if (request.Policy == VacationFractionationPolicy.ReviewRequired)
            throw new ArgumentException("ReviewRequired no es una polÃ­tica persistible.", nameof(request));
        if (request.Policy == VacationFractionationPolicy.CustomEntitlement
            && request.SpecialEntitlement is not > 0m)
            throw new ArgumentException("CustomEntitlement exige un derecho especial mayor que cero.", nameof(request));
        if (request.Policy != VacationFractionationPolicy.CustomEntitlement
            && request.SpecialEntitlement is not null)
            throw new ArgumentException("DerechoEspecial solo aplica a CustomEntitlement.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.PolicyVersion))
            throw new ArgumentException("PoliticaVersion es obligatoria.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new ArgumentException("Motivo es obligatorio.", nameof(request));
        if (!VacationFractionationPolicyOrigin.IsValid(request.Origin?.Trim()))
            throw new ArgumentException("Origen de polÃ­tica invÃ¡lido.", nameof(request));
        if (request.PolicyVersion.Trim().Length > 40)
            throw new ArgumentException("PoliticaVersion supera 40 caracteres.", nameof(request));
        if (request.Reason.Trim().Length > 1000)
            throw new ArgumentException("Motivo supera 1000 caracteres.", nameof(request));
        if (request.ResponsibleEmail?.Trim().Length > 300)
            throw new ArgumentException("ResponsableEmail supera 300 caracteres.", nameof(request));
    }

    private static bool IsSame(
        VacationFractionationPolicyRecord existing,
        string policy,
        string version,
        decimal? specialEntitlement,
        string reason,
        string origin,
        int? responsibleEmployeeId,
        string? responsibleEmail) =>
        string.Equals(existing.Policy, policy, StringComparison.Ordinal)
        && string.Equals(existing.PolicyVersion, version, StringComparison.Ordinal)
        && existing.SpecialEntitlement == specialEntitlement
        && string.Equals(existing.Reason, reason, StringComparison.Ordinal)
        && string.Equals(existing.Origin, origin, StringComparison.Ordinal)
        && existing.ResponsibleEmployeeId == responsibleEmployeeId
        && string.Equals(existing.ResponsibleEmail, NormalizeEmail(responsibleEmail), StringComparison.OrdinalIgnoreCase);

    private static string? NormalizeEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) ? null : email.Trim();

    internal static VacationFractionationPersistedPolicy Map(VacationFractionationPolicyRecord policy) =>
        new(
            policy.EmployeeId,
            policy.VinculoLaboralId,
            policy.EarningPeriodId,
            VacationFractionationPersistenceMap.PolicyFromDb(policy.Policy),
            policy.PolicyVersion,
            policy.SpecialEntitlement,
            policy.AdoptedAt,
            policy.Reason,
            policy.Origin,
            policy.ResponsibleEmployeeId,
            policy.ResponsibleEmail,
            policy.ModifiedAt,
            policy.ModifiedByEmployeeId,
            policy.ModifiedByEmail);
}

public sealed class VacationFractionationAdoptionRejectedException(string message) : InvalidOperationException(message);
public sealed class VacationFractionationAdoptionConflictException(string message) : InvalidOperationException(message);

public static class VacationFractionationAdoptionRules
{
    public static bool CanAdopt(
        VacationFractionationDiagnostic diagnostic,
        VacationFractionationPolicy policy,
        decimal? specialEntitlement,
        out string reason)
    {
        if (diagnostic.FunctionalState == VacationFractionationFunctionalState.PendingConsolidation)
        {
            reason = "El perÃ­odo continÃºa en devengo.";
            return false;
        }
        if (diagnostic.Issues.Any(issue => issue.Type is VacationFractionationIssueType.IdentityAmbiguous
            or VacationFractionationIssueType.NegativeBalance
            or VacationFractionationIssueType.ReservationConflict
            or VacationFractionationIssueType.PostAdoptionConflict
            or VacationFractionationIssueType.InsufficientEvidence
            or VacationFractionationIssueType.PersistedPolicyConflict))
        {
            reason = "El diagnÃ³stico vigente contiene un conflicto o evidencia incompleta.";
            return false;
        }
        if (policy == VacationFractionationPolicy.CustomEntitlement)
        {
            var specialOnly = diagnostic.Issues.All(issue => issue.Type == VacationFractionationIssueType.SpecialEntitlement);
            var entitlementMatches = specialEntitlement is > 0m
                                     && specialEntitlement == diagnostic.NominalEntitlement
                                     && specialEntitlement == diagnostic.RecognizedEntitlement;
            if (!specialOnly || !entitlementMatches
                || diagnostic.FunctionalState != VacationFractionationFunctionalState.ReviewRequired)
            {
                reason = "CustomEntitlement requiere un derecho especial reconocido y conciliado exactamente; no infiere bloques.";
                return false;
            }
        }
        else if (policy != diagnostic.Policy || diagnostic.Policy == VacationFractionationPolicy.ReviewRequired)
        {
            reason = "La polÃ­tica candidata no coincide con la polÃ­tica que propone el diagnÃ³stico actual.";
            return false;
        }
        reason = string.Empty;
        return true;
    }
}




