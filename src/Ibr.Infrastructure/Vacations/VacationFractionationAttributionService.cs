using System.Collections.Concurrent;
using System.Data;
using System.Text.Json;
using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Fractionation;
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




