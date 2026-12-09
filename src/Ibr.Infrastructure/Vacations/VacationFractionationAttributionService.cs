using System.Collections.Concurrent;
using System.Data;
using System.Text.Json;
using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Escritura explÃ­cita de atribuciones. No se llama desde consultas ni simulaciones. Serializa
/// por la clave de polÃ­tica y valida capacidades agregadas antes de insertar o modificar.
/// </summary>
public sealed class VacationFractionationAttributionService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IImpersonationWriteGuard writeGuard,
    TimeProvider clock,
    VacationFractionationService? fractionationService = null)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new();
    private readonly VacationFractionationService _fractionationService =
        fractionationService ?? new(dbContextFactory, clock);

    /// <summary>
    /// Reemplaza todas las patas de atribución de un plan dentro de la transacción que posee el
    /// llamador. La operación valida el conjunto agregado y deja que SQL temporal conserve las
    /// versiones anteriores de las filas sustituidas.
    /// </summary>
    public async Task ReplacePlanDistributionAsync(
        IbrDbContext db,
        VacationPlan plan,
        IReadOnlyList<VacationPlanningAllocationLeg> legs,
        int? actorEmployeeId,
        string? actorEmail,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (plan.Id <= 0 || plan.EmployeeId <= 0)
            throw new ArgumentException("El plan debe estar persistido antes de atribuirlo.", nameof(plan));

        var ordered = legs.OrderBy(leg => leg.StartDate).ThenBy(leg => leg.EndDate).ToList();
        if (ordered.Count == 0 || ordered.Sum(leg => leg.Days) != plan.DiasPropuestos)
            throw new InvalidOperationException("La distribución debe cubrir exactamente los días del plan.");
        if (ordered.Any(leg => leg.StartDate < plan.FechaInicioPropuesta
                               || leg.EndDate > plan.FechaFinPropuesta
                               || leg.EndDate < leg.StartDate
                               || leg.EndDate.DayNumber - leg.StartDate.DayNumber + 1 != leg.Days
                               || string.IsNullOrWhiteSpace(leg.VinculoLaboralId)
                               || string.IsNullOrWhiteSpace(leg.EarningPeriodId)))
            throw new InvalidOperationException("La distribución contiene fechas o identidad de período inválidas.");
        for (var index = 1; index < ordered.Count; index++)
            if (ordered[index].StartDate <= ordered[index - 1].EndDate)
                throw new InvalidOperationException("Los tramos de la distribución no pueden superponerse.");
        if (ordered.Any(leg => leg.Block == VacationFractionationBlock.Fixed7 && leg.Days != 7
                               || leg.Block == VacationFractionationBlock.Fixed8 && leg.Days != 8))
            throw new InvalidOperationException("Un bloque fijo debe conservar sus 7 u 8 días consecutivos.");

        var asOf = clock.PeruToday();
        var groups = ordered.GroupBy(leg => (leg.VinculoLaboralId.Trim(), leg.EarningPeriodId.Trim()))
            .OrderBy(group => group.Key.Item1, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Key.Item2, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var group in groups)
            await VacationFractionationConcurrencyLocks.LockForEligibilityAsync(
                db, plan.EmployeeId, group.Key.Item1, group.Key.Item2, asOf, cancellationToken);

        var diagnostics = await _fractionationService.BuildAsync(
            db, [plan.EmployeeId], asOf, excludePlanId: plan.Id,
            includePersistedMetadata: true, cancellationToken: cancellationToken);
        var requests = ordered.GroupBy(leg =>
                (Vinculo: leg.VinculoLaboralId.Trim(), Earning: leg.EarningPeriodId.Trim(), leg.Block))
            .Select(group => new VacationFractionationAttributionWriteRequest(
                plan.EmployeeId, group.Key.Vinculo, group.Key.Earning,
                VacationFractionationOriginType.Plan, plan.Id, group.Key.Block,
                group.Sum(leg => leg.Days), VacationFractionationAttribution.Confirmed,
                JsonSerializer.Serialize(group.Select(leg => new
                {
                    leg.Period, leg.StartDate, leg.EndDate, leg.Days, leg.Policy, Block = leg.Block
                }), new JsonSerializerOptions(JsonSerializerDefaults.Web)), actorEmployeeId, actorEmail))
            .ToList();
        foreach (var request in requests)
        {
            Validate(request);
            var policy = await db.VacationFractionationPolicies.AsNoTracking().FirstOrDefaultAsync(row =>
                row.EmployeeId == plan.EmployeeId
                && row.VinculoLaboralId == request.VinculoLaboralId
                && row.EarningPeriodId == request.EarningPeriodId, cancellationToken)
                ?? throw new InvalidOperationException("No existe una política adoptada para el período atribuido.");
            if (ordered.First(leg => leg.VinculoLaboralId.Trim() == request.VinculoLaboralId
                                     && leg.EarningPeriodId.Trim() == request.EarningPeriodId
                                     && leg.Block == request.Block).Policy
                != VacationFractionationPersistenceMap.PolicyFromDb(policy.Policy))
                throw new InvalidOperationException("La política del período cambió; vuelve a simular la distribución.");
            if (!await IsEffectiveOriginAsync(db, plan.EmployeeId, request.VinculoLaboralId,
                    request.EarningPeriodId, request.OriginType, request.OriginId,
                    request.Attribution, cancellationToken))
                throw new InvalidOperationException("El plan ya no es un origen vigente para atribución.");
            var diagnostic = diagnostics.FirstOrDefault(row =>
                string.Equals(row.VinculoLaboralId, request.VinculoLaboralId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(row.EarningPeriodId, request.EarningPeriodId, StringComparison.OrdinalIgnoreCase));
            if (diagnostic is null || !diagnostic.IsPolicyPersisted)
                throw new InvalidOperationException("El período no tiene una política adoptada y verificable.");

            var blockName = VacationFractionationPersistenceMap.BlockToDb(request.Block);
            var pending = request.Block switch
            {
                VacationFractionationBlock.Fixed7 => diagnostic.Fixed7.Pending,
                VacationFractionationBlock.Fixed8 => diagnostic.Fixed8.Pending,
                VacationFractionationBlock.Flexible => diagnostic.Flexible.Pending,
                _ => 0m
            };
            var inferred = request.Block switch
            {
                VacationFractionationBlock.Fixed7 => Math.Min(diagnostic.Fixed7.InferredReserved, diagnostic.Flexible.Pending),
                VacationFractionationBlock.Fixed8 => Math.Min(diagnostic.Fixed8.InferredReserved, diagnostic.Flexible.Pending),
                _ => 0m
            };
            if (request.Days > pending + inferred + 0.00005m)
                throw new InvalidOperationException($"La capacidad del bloque {blockName} se excede: disponible {pending + inferred:0.####}, solicitado {request.Days:0.####}.");
        }

        var oldRows = await db.VacationFractionationAttributions.Where(row =>
            row.EmployeeId == plan.EmployeeId
            && row.OriginType == VacationFractionationOriginType.Plan
            && row.OriginId == plan.Id).ToListAsync(cancellationToken);
        db.VacationFractionationAttributions.RemoveRange(oldRows);
        db.VacationFractionationAttributions.AddRange(requests.Select(request => new VacationFractionationAttributionRecord
        {
            EmployeeId = request.EmployeeId,
            VinculoLaboralId = request.VinculoLaboralId,
            EarningPeriodId = request.EarningPeriodId,
            OriginType = request.OriginType,
            OriginId = request.OriginId,
            Block = VacationFractionationPersistenceMap.BlockToDb(request.Block),
            Days = request.Days,
            Attribution = VacationFractionationPersistenceMap.AttributionToDb(request.Attribution),
            EvidenceJson = request.EvidenceJson,
            CreatedAt = clock.UtcStamp(),
            CreatedByEmployeeId = actorEmployeeId,
            CreatedByEmail = Normalize(actorEmail)
        }));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<VacationFractionationAttributionWriteResult> SaveAsync(
        VacationFractionationAttributionWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        Validate(request);
        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        var now = clock.UtcStamp();
        var vinculo = request.VinculoLaboralId.Trim();
        var earning = request.EarningPeriodId.Trim();
        var originType = request.OriginType.Trim();
        var block = VacationFractionationPersistenceMap.BlockToDb(request.Block);
        var attribution = VacationFractionationPersistenceMap.AttributionToDb(request.Attribution);
        var email = Normalize(request.ActorEmail);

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

            var policy = await db.VacationFractionationPolicies
                .FirstOrDefaultAsync(row => row.EmployeeId == request.EmployeeId
                                            && row.VinculoLaboralId == vinculo
                                            && row.EarningPeriodId == earning,
                    cancellationToken)
                ?? throw new InvalidOperationException(
                    "No existe una polÃ­tica adoptada para el vÃ­nculo y perÃ­odo; no se puede atribuir.");

            var effectiveOrigin = await IsEffectiveOriginAsync(
                db, request.EmployeeId, vinculo, earning, request.OriginType, request.OriginId,
                request.Attribution, cancellationToken);
            if (!effectiveOrigin)
                throw new InvalidOperationException("El origen de la atribuciÃ³n no estÃ¡ vigente o no tiene evidencia suficiente.");

            var existing = await db.VacationFractionationAttributions
                .FirstOrDefaultAsync(row => row.EmployeeId == request.EmployeeId
                                            && row.VinculoLaboralId == vinculo
                                            && row.EarningPeriodId == earning
                                            && row.OriginType == originType
                                            && row.OriginId == request.OriginId
                                            && row.Block == block,
                    cancellationToken);

            await ValidateCapacityAsync(
                db, policy, request, block, vinculo, earning, existing?.Days ?? 0m, cancellationToken);

            VacationFractionationAttributionWriteStatus status;
            if (existing is null)
            {
                existing = new VacationFractionationAttributionRecord
                {
                    EmployeeId = request.EmployeeId,
                    VinculoLaboralId = vinculo,
                    EarningPeriodId = earning,
                    OriginType = originType,
                    OriginId = request.OriginId,
                    Block = block,
                    Days = request.Days,
                    Attribution = attribution,
                    EvidenceJson = Normalize(request.EvidenceJson),
                    CreatedAt = now,
                    CreatedByEmployeeId = request.ActorEmployeeId,
                    CreatedByEmail = email
                };
                db.VacationFractionationAttributions.Add(existing);
                status = VacationFractionationAttributionWriteStatus.Created;
            }
            else if (existing.Days == request.Days
                     && string.Equals(existing.Attribution, attribution, StringComparison.Ordinal)
                     && string.Equals(existing.EvidenceJson, Normalize(request.EvidenceJson), StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken);
                return new VacationFractionationAttributionWriteResult(
                    VacationFractionationAttributionWriteStatus.Unchanged,
                    VacationFractionationAttributionReader.Map(existing));
            }
            else
            {
                existing.Days = request.Days;
                existing.Attribution = attribution;
                existing.EvidenceJson = Normalize(request.EvidenceJson);
                existing.ModifiedAt = now;
                existing.ModifiedByEmployeeId = request.ActorEmployeeId;
                existing.ModifiedByEmail = email;
                status = VacationFractionationAttributionWriteStatus.Updated;
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new VacationFractionationAttributionWriteResult(
                status, VacationFractionationAttributionReader.Map(existing));
            });
        }
        finally
        {
            if (useLocalGate) gate.Release();
        }
    }

    private static void Validate(VacationFractionationAttributionWriteRequest request)
    {
        if (request.EmployeeId <= 0)
            throw new ArgumentException("EmployeeID es obligatorio.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.VinculoLaboralId)
            || string.IsNullOrWhiteSpace(request.EarningPeriodId))
            throw new ArgumentException("La identidad laboral y el perÃ­odo son obligatorios.", nameof(request));
        if (!VacationFractionationOriginType.IsValid(request.OriginType?.Trim()))
            throw new ArgumentException("OrigenTipo invÃ¡lido.", nameof(request));
        if (request.OriginId <= 0)
            throw new ArgumentException("OrigenID debe ser mayor que cero.", nameof(request));
        if (request.Days <= 0m)
            throw new ArgumentException("Dias debe ser mayor que cero.", nameof(request));
        if (request.Block == VacationFractionationBlock.Fixed7 && request.Days != 7m)
            throw new ArgumentException("Fijo7 exige exactamente 7 dÃ­as.", nameof(request));
        if (request.Block == VacationFractionationBlock.Fixed8 && request.Days != 8m)
            throw new ArgumentException("Fijo8 exige exactamente 8 dÃ­as.", nameof(request));
        if (request.Block == VacationFractionationBlock.Unclassified
            != (request.Attribution == VacationFractionationAttribution.Unresolved))
            throw new ArgumentException("NoResuelta debe usarse juntos para bloque y atribuciÃ³n.", nameof(request));
        if (string.Equals(request.OriginType?.Trim(), VacationFractionationOriginType.Purchase, StringComparison.Ordinal)
            && request.Block is not (VacationFractionationBlock.Flexible or VacationFractionationBlock.Unclassified))
            throw new ArgumentException("Una compra solo puede atribuirse a Flexible o NoResuelta.", nameof(request));
        if (request.Attribution == VacationFractionationAttribution.Confirmed
            && request.ActorEmployeeId is null
            && string.IsNullOrWhiteSpace(request.ActorEmail))
            throw new ArgumentException("Una atribuciÃ³n Confirmada exige actor.", nameof(request));
        if (request.EvidenceJson is { Length: > 0 } json && !IsValidJson(json))
            throw new ArgumentException("EvidenciaJson no es JSON vÃ¡lido.", nameof(request));
    }

    private async Task ValidateCapacityAsync(
        IbrDbContext db,
        VacationFractionationPolicyRecord policy,
        VacationFractionationAttributionWriteRequest request,
        string block,
        string vinculo,
        string earning,
        decimal existingDays,
        CancellationToken cancellationToken)
    {
            var asOf = clock.PeruToday();
            var expiredPolicy = await VacationFractionationConcurrencyLocks.GetExpiredPolicyAsync(
                db, asOf, cancellationToken);
            var diagnostics = await _fractionationService.BuildAsync(
                db, [request.EmployeeId], asOf,
                includePersistedMetadata: true,
                excludePlanId: string.Equals(request.OriginType, VacationFractionationOriginType.Plan, StringComparison.Ordinal)
                    ? request.OriginId : null,
                cancellationToken: cancellationToken,
                excludeVacationId: string.Equals(request.OriginType, VacationFractionationOriginType.Request, StringComparison.Ordinal)
                    ? request.OriginId : null,
                excludePurchaseId: string.Equals(request.OriginType, VacationFractionationOriginType.Purchase, StringComparison.Ordinal)
                    ? request.OriginId : null,
                expiredPolicyOverride: expiredPolicy);
            var diagnostic = diagnostics.FirstOrDefault(row =>
                string.Equals(row.VinculoLaboralId, vinculo, StringComparison.OrdinalIgnoreCase)
                && string.Equals(row.EarningPeriodId, earning, StringComparison.OrdinalIgnoreCase));
            if (diagnostic is null
                || diagnostic.Policy != VacationFractionationPersistenceMap.PolicyFromDb(policy.Policy)
                || diagnostic.Issues.Any(issue => issue.Type is VacationFractionationIssueType.IdentityAmbiguous
                    or VacationFractionationIssueType.NegativeBalance
                    or VacationFractionationIssueType.ReservationConflict
                    or VacationFractionationIssueType.PostAdoptionConflict
                    or VacationFractionationIssueType.InsufficientEvidence
                    or VacationFractionationIssueType.PersistedPolicyConflict
                    or VacationFractionationIssueType.SpecialEntitlement))
                throw new InvalidOperationException("No se puede validar la atribuciÃ³n con el diagnÃ³stico actual; requiere revisiÃ³n.");

            var pending = block switch
            {
                "Fijo7" => diagnostic.Fixed7.Pending,
                "Fijo8" => diagnostic.Fixed8.Pending,
                "Flexible" => diagnostic.Flexible.Pending,
                _ => 0m
            };
            var inferredFixedCapacity = block switch
            {
                "Fijo7" => Math.Min(diagnostic.Fixed7.InferredReserved, diagnostic.Flexible.Pending),
                "Fijo8" => Math.Min(diagnostic.Fixed8.InferredReserved, diagnostic.Flexible.Pending),
                _ => 0m
            };
            // Atribuciones inferidas pueden reasignarse a flexible si existe capacidad. Las
            // confirmadas permanecen reservadas y nunca se desplazan para acreditar otro bloque.
            var availableIncludingOwn = pending + inferredFixedCapacity + existingDays;
            if (request.Days > availableIncludingOwn + 0.00005m)
                throw new InvalidOperationException(
                    $"La capacidad del bloque {block} se excede: disponible {availableIncludingOwn:0.####}, solicitado {request.Days:0.####}.");
            return;
    }

    private static async Task<bool> IsEffectiveOriginAsync(
        IbrDbContext db,
        int employeeId,
        string vinculo,
        string earning,
        string originType,
        int originId,
        VacationFractionationAttribution attribution,
        CancellationToken cancellationToken)
    {
        if (string.Equals(originType, VacationFractionationOriginType.Request, StringComparison.Ordinal))
        {
            var request = await db.VacationRequests.AsNoTracking()
                .FirstOrDefaultAsync(row => row.VacationId == originId && row.EmployeeId == employeeId,
                    cancellationToken);
            return request is not null
                   && request.RequiereAuditoria != true
                   && string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase);
        }

        if (string.Equals(originType, VacationFractionationOriginType.Plan, StringComparison.Ordinal))
        {
            var plan = await db.VacationPlans.AsNoTracking()
                .FirstOrDefaultAsync(row => row.Id == originId && row.EmployeeId == employeeId,
                    cancellationToken);
            if (plan is null || plan.DeletedAt is not null) return false;
            if (plan.SolicitudId is not { } requestId) return true;

            var linked = await db.VacationRequests.AsNoTracking()
                .FirstOrDefaultAsync(row => row.VacationId == requestId, cancellationToken);
            return linked is null
                   || !string.Equals(linked.Status, "approved", StringComparison.OrdinalIgnoreCase);
        }

        if (string.Equals(originType, VacationFractionationOriginType.Purchase, StringComparison.Ordinal))
        {
            var purchase = await db.AcuerdosCompra.AsNoTracking()
                .FirstOrDefaultAsync(row => row.Id == originId && row.EmployeeId == employeeId,
                    cancellationToken);
            return purchase is not null
                   && purchase.DocumentoFirmado
                   && !string.Equals(purchase.Estado, "Anulado", StringComparison.OrdinalIgnoreCase)
                   && string.Equals(purchase.PeriodoComprado, earning, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool IsValidJson(string json)
    {
        try
        {
            using var _ = JsonDocument.Parse(json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}




