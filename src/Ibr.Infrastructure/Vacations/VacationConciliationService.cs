using System.Text.Json;
using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Application.Vacations.Communication;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Lectura y resolución de diferencias entre planes locales y solicitudes oficiales de Buk.
/// Reutiliza los métodos existentes de IVacationTeamService; no ejecuta aprobaciones ni rechazos
/// en Buk y no altera el estado oficial de la solicitud.
/// </summary>
public sealed class VacationConciliationService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationTeamService teamService,
    IImpersonationWriteGuard? writeGuard,
    TimeProvider clock,
    IOptions<PlanificacionControlOptions>? controlOptions = null,
    IPlanningLedgerReader? planningLedgerReader = null,
    IVacationPlanningGate? vacationPlanningGate = null) : IVacationConciliationService
{
    private readonly DateOnly planningControlStart = controlOptions?.Value.FechaInicioControlPlanificacion ?? PlanificacionControlOptions.DefaultStart;
    private static readonly string[] ClosedStatuses = ["rejected", "cancelled", "canceled"];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<PlanificacionConciliacionPageDto?> GetAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        if (!unrestricted && !await teamService.IsInScopeAsync(bossEmployeeId, employeeId, cancellationToken))
            return null;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (vacationPlanningGate is null)
            await VacationPlanReconciler.ReconcileAsync(db, [employeeId], clock, cancellationToken, planningLedgerReader);
        else if (await vacationPlanningGate.TryEnterPlanningReconciliationAsync(cancellationToken) is { } reconciliationLease)
            await using (reconciliationLease)
                await VacationPlanReconciler.ReconcileAsync(db, [employeeId], clock, cancellationToken, planningLedgerReader);

        var employee = await db.Employees.AsNoTracking()
            .FirstOrDefaultAsync(row => row.EmployeeId == employeeId, cancellationToken);
        if (employee is null) return null;

        var requests = await db.VacationRequests.AsNoTracking()
            .Where(request => request.EmployeeId == employeeId
                              && request.VacationId > 0
                              && !ClosedStatuses.Contains(request.Status))
            .OrderBy(request => request.StartDate)
            .ThenBy(request => request.VacationId)
            .ToListAsync(cancellationToken);
        var plans = await db.VacationPlans.AsNoTracking()
            .Where(plan => plan.EmployeeId == employeeId)
            .OrderBy(plan => plan.FechaInicioPropuesta)
            .ThenBy(plan => plan.Id)
            .ToListAsync(cancellationToken);
        var logs = await db.PlanificacionConciliacionLogs.AsNoTracking()
            .Where(log => log.EmployeeId == employeeId)
            .OrderByDescending(log => log.Fecha)
            .Take(200)
            .ToListAsync(cancellationToken);
        var sync = await GetSyncStatusAsync(db, cancellationToken);
        var coverage = PlanningCoverageBuilder.Build(new PlanningCoverageInput(
            employeeId,
            clock.PeruToday(),
            0m,
            PlanningCoverageReader.MapPlans(plans),
            PlanningCoverageReader.MapRequests(requests),
            HistoricalRegularizationStart: planningControlStart));
        var items = BuildItems(employeeId, plans, requests, logs, coverage.HistoricalRequestIds);
        var counts = items
            .GroupBy(item => item.Clasificacion)
            .ToDictionary(group => group.Key, group => group.Count());

        return new PlanificacionConciliacionPageDto(
            employee.EmployeeId,
            employee.FullName,
            items,
            counts,
            coverage.PendingConciliations,
            sync);
    }

    public async Task<PlanificacionConciliacionResolveResult> ResolveAsync(
        PlanificacionConciliacionResolveRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null)
            await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var planningWrite = vacationPlanningGate is null
            ? NoopAsyncDisposable.Instance
            : await vacationPlanningGate.EnterPlanningWriteAsync(cancellationToken);

        if (!request.Unrestricted && !await teamService.IsInScopeAsync(request.BossEmployeeId, request.EmployeeId, cancellationToken))
            return new(false, "El colaborador no está en tu equipo.", null);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var plan = request.PlanId is { } planId
            ? await db.VacationPlans.AsNoTracking().FirstOrDefaultAsync(row => row.Id == planId && row.EmployeeId == request.EmployeeId, cancellationToken)
            : null;
        var vacation = request.VacationId is { } vacationId
            ? await db.VacationRequests.AsNoTracking().FirstOrDefaultAsync(row => row.VacationId == vacationId && row.EmployeeId == request.EmployeeId, cancellationToken)
            : null;

        var before = new
        {
            Plan = plan is null ? null : PlanEvidence(plan),
            Solicitud = vacation is null ? null : RequestEvidence(vacation)
        };
        var justificacion = string.IsNullOrWhiteSpace(request.Justificacion)
            ? null
            : request.Justificacion.Trim();

        string decision = request.Decision.Trim().ToUpperInvariant();
        VacationPlanResult? result = null;

        switch (decision)
        {
            case PlanificacionConciliacionDecision.Adaptar:
                if (plan is null || vacation is null)
                    return new(false, "Selecciona una planificación y una solicitud.", null);
                if (vacation.RequiereAuditoria == true || IsClosed(vacation))
                    return new(false, "La solicitud no está vigente en Buk.", null);
                result = await teamService.AjustarPlanASolicitudAsync(
                    request.BossEmployeeId, plan.Id, vacation.VacationId, request.Unrestricted, cancellationToken, request.Allocation);
                if (!result.Succeeded)
                    return new(false, result.Error, null);
                justificacion ??= $"Plan original {DateText(plan.FechaInicioPropuesta, plan.FechaFinPropuesta)} adaptado a BUK {DateText(vacation.StartDate, vacation.EndDate)}.";
                break;

            case PlanificacionConciliacionDecision.Mantener:
                if (plan is null || vacation is null)
                    return new(false, "Selecciona una planificación y una solicitud.", null);
                if (vacation.RequiereAuditoria == true || IsClosed(vacation))
                    return new(false, "La solicitud no está vigente en Buk.", null);
                justificacion ??= "Se mantiene la planificación local y se solicita corregir la solicitud en BUK.";
                break;

            case PlanificacionConciliacionDecision.Emparejar:
                if (plan is null || vacation is null)
                    return new(false, "Selecciona una planificación y una solicitud.", null);
                if (vacation.RequiereAuditoria == true || IsClosed(vacation))
                    return new(false, "La solicitud no está vigente en Buk.", null);
                if (plan.FechaInicioPropuesta != vacation.StartDate || plan.FechaFinPropuesta != vacation.EndDate)
                    return new(false, "Para fechas distintas usa Adaptar planificación a BUK. El emparejamiento manual solo une coincidencias exactas.", null);
                result = await teamService.EmparejarPlanConSolicitudAsync(
                    request.BossEmployeeId, plan.Id, vacation.VacationId, request.Unrestricted, cancellationToken);
                if (!result.Succeeded)
                    return new(false, result.Error, null);
                justificacion ??= $"Emparejamiento manual de la solicitud #{vacation.VacationId} con el plan #{plan.Id}.";
                break;

            case PlanificacionConciliacionDecision.Incorporar:
                if (vacation is null)
                    return new(false, "Selecciona una solicitud sin planificación.", null);
                if (vacation.RequiereAuditoria == true || IsClosed(vacation))
                    return new(false, "La solicitud no está vigente en Buk.", null);
                result = await teamService.VincularSolicitudAMatrizAsync(
                    request.BossEmployeeId,
                    vacation.VacationId,
                    request.Unrestricted,
                    createdByEmail: null,
                    cancellationToken,
                    request.Allocation);
                if (!result.Succeeded)
                    return new(false, result.Error, null);
                justificacion ??= $"Solicitud #{vacation.VacationId} incorporada a la planificación local.";
                break;

            default:
                return new(false, "Decisión de conciliación no reconocida.", null);
        }

        var planAfter = result?.PlanId is { } resultingPlanId
            ? await db.VacationPlans.AsNoTracking().FirstOrDefaultAsync(row => row.Id == resultingPlanId, cancellationToken)
            : plan;
        var vacationAfter = vacation is null
            ? null
            : await db.VacationRequests.AsNoTracking().FirstOrDefaultAsync(row => row.VacationId == vacation.VacationId, cancellationToken);

        var log = new PlanificacionConciliacionLog
        {
            EmployeeId = request.EmployeeId,
            UsuarioEmployeeId = request.BossEmployeeId,
            Accion = decision,
            PlanIds = planAfter?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? plan?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            SolicitudIds = vacation?.VacationId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ConnectId = planAfter?.ConnectId ?? plan?.ConnectId,
            Justificacion = justificacion is { Length: > 1000 } ? justificacion[..1000] : justificacion,
            AntesJson = JsonSerializer.Serialize(before, JsonOptions),
            DespuesJson = JsonSerializer.Serialize(new
            {
                Plan = planAfter is null ? null : PlanEvidence(planAfter),
                Solicitud = vacationAfter is null ? null : RequestEvidence(vacationAfter)
            }, JsonOptions),
            Fecha = clock.UtcStamp()
        };
        db.PlanificacionConciliacionLogs.Add(log);
        await db.SaveChangesAsync(cancellationToken);

        return new(true, null, DecisionDetail(decision));
    }

    public async Task<RegularizacionHistoricaPlanesResult> RegularizarHistoricosAsync(
        RegularizacionHistoricaPlanesRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null)
            await writeGuard.EnsureCanWriteAsync(cancellationToken);

        var planIds = request.PlanIds.Where(id => id > 0).Distinct().ToArray();
        if (planIds.Length == 0)
            return new(false, "Selecciona al menos un plan para regularizar.", 0, 0, 0, []);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var result = new RegularizacionHistoricaPlanesResult(false, "No se ejecutó la regularización.", planIds.Length, 0, 0, []);

        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var plans = await db.VacationPlans
                .Where(plan => planIds.Contains(plan.Id))
                .ToListAsync(cancellationToken);
            if (plans.Count != planIds.Length)
            {
                result = new(false, "Uno o más planes ya no existen. No se escribió ningún cambio.", planIds.Length, 0, 0, []);
                await transaction.RollbackAsync(cancellationToken);
                return;
            }

            var solicitudesIds = plans
                .Where(plan => plan.SolicitudId is not null)
                .Select(plan => plan.SolicitudId!.Value)
                .Distinct()
                .ToArray();
            var vacationRequests = await db.VacationRequests.AsNoTracking()
                .Where(vacation => solicitudesIds.Contains(vacation.VacationId))
                .ToDictionaryAsync(vacation => vacation.VacationId, cancellationToken);

            var candidates = new List<(VacationPlan Plan, VacationRequest Request)>();
            var omitted = 0;
            var errors = new List<string>();
            foreach (var plan in plans.OrderBy(plan => plan.Id))
            {
                if (IsAlreadyRegularized(plan))
                {
                    omitted++;
                    continue;
                }

                if (plan.DeletedAt is not null)
                {
                    errors.Add($"Plan #{plan.Id}: está eliminado.");
                    continue;
                }

                if (!string.Equals(plan.Estado, VacationPlanStatus.Confirmado, StringComparison.Ordinal))
                {
                    errors.Add($"Plan #{plan.Id}: no está confirmado.");
                    continue;
                }

                if (!string.Equals(plan.Origen, VacationPlanOrigin.BukEspejo, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Plan #{plan.Id}: su origen no es espejo de Buk.");
                    continue;
                }

                if (plan.SolicitudId is null || !vacationRequests.TryGetValue(plan.SolicitudId.Value, out var vacation))
                {
                    errors.Add($"Plan #{plan.Id}: no tiene una solicitud vinculada.");
                    continue;
                }

                if (vacation.EmployeeId != plan.EmployeeId)
                {
                    errors.Add($"Plan #{plan.Id}: la solicitud pertenece a otro colaborador.");
                    continue;
                }

                if (vacation.RequiereAuditoria == true
                    || !string.Equals(vacation.Status, "approved", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Plan #{plan.Id}: la solicitud no es una aprobación vigente.");
                    continue;
                }

                if (vacation.EndDate < request.Desde || vacation.EndDate > request.Hasta)
                {
                    errors.Add($"Plan #{plan.Id}: la solicitud finaliza fuera del periodo autorizado.");
                    continue;
                }

                if (vacation.StartDate != plan.FechaInicioPropuesta
                    || vacation.EndDate != plan.FechaFinPropuesta
                    || vacation.CalendarDays != plan.DiasPropuestos)
                {
                    errors.Add($"Plan #{plan.Id}: fechas o días no coinciden con la solicitud.");
                    continue;
                }

                if (await db.VacationPlans.AnyAsync(other => other.Id != plan.Id
                        && other.EmployeeId == plan.EmployeeId
                        && other.DeletedAt == null
                        && other.SolicitudId == plan.SolicitudId, cancellationToken))
                {
                    errors.Add($"Plan #{plan.Id}: existe otro plan vinculado a la misma solicitud.");
                    continue;
                }

                if (await db.VacationPlans.AnyAsync(other => other.Id != plan.Id
                        && other.EmployeeId == plan.EmployeeId
                        && other.DeletedAt == null
                        && other.FechaInicioPropuesta <= vacation.EndDate
                        && other.FechaFinPropuesta >= vacation.StartDate, cancellationToken))
                {
                    errors.Add($"Plan #{plan.Id}: se superpone con otro plan del colaborador.");
                    continue;
                }

                if (await db.VacationRequests.AnyAsync(other => other.VacationId != vacation.VacationId
                        && other.EmployeeId == vacation.EmployeeId
                        && other.RequiereAuditoria != true
                        && !ClosedStatuses.Contains(other.Status)
                        && other.StartDate <= vacation.EndDate
                        && other.EndDate >= vacation.StartDate, cancellationToken))
                {
                    errors.Add($"Plan #{plan.Id}: se superpone con otra solicitud vigente del colaborador.");
                    continue;
                }

                if (await db.VacationRequests.AnyAsync(other => other.VacationId != vacation.VacationId
                        && other.EmployeeId == vacation.EmployeeId
                        && other.RequiereAuditoria != true
                        && !ClosedStatuses.Contains(other.Status)
                        && other.StartDate == vacation.StartDate
                        && other.EndDate == vacation.EndDate, cancellationToken))
                {
                    errors.Add($"Plan #{plan.Id}: existen varias solicitudes con las mismas fechas.");
                    continue;
                }

                candidates.Add((plan, vacation));
            }

            if (errors.Count > 0)
            {
                result = new(false, string.Join(" ", errors), planIds.Length, 0, omitted, []);
                await transaction.RollbackAsync(cancellationToken);
                return;
            }

            var now = clock.UtcStamp();
            var justificacion = string.IsNullOrWhiteSpace(request.Justificacion)
                ? $"Regularización histórica {request.Desde:yyyy-MM-dd} a {request.Hasta:yyyy-MM-dd}."
                : request.Justificacion.Trim();
            if (justificacion.Length > 1000) justificacion = justificacion[..1000];

            foreach (var (plan, vacation) in candidates)
            {
                var before = new
                {
                    Plan = PlanEvidence(plan),
                    Solicitud = RequestEvidence(vacation)
                };

                plan.Origen = VacationPlanOrigin.BukIncorporado;
                plan.Observaciones = $"{VacationPlanOrigin.IncorporadoPrefix} - Regularización histórica - Solicitud #{vacation.VacationId}";
                plan.UpdatedAt = now;

                db.PlanificacionConciliacionLogs.Add(new PlanificacionConciliacionLog
                {
                    EmployeeId = plan.EmployeeId,
                    UsuarioEmployeeId = request.ActorEmployeeId,
                    Accion = PlanificacionConciliacionDecision.Incorporar,
                    PlanIds = plan.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    SolicitudIds = vacation.VacationId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ConnectId = plan.ConnectId,
                    Justificacion = justificacion,
                    AntesJson = JsonSerializer.Serialize(before, JsonOptions),
                    DespuesJson = JsonSerializer.Serialize(new
                    {
                        Plan = PlanEvidence(plan),
                        Solicitud = RequestEvidence(vacation)
                    }, JsonOptions),
                    Fecha = now
                });
            }

            if (candidates.Count > 0) await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            var afectados = candidates.Select(item => item.Plan.EmployeeId).Distinct().OrderBy(id => id).ToList();
            result = new(true, null, planIds.Length, candidates.Count, omitted, afectados);
        });

        return result;
    }

    private static bool IsAlreadyRegularized(VacationPlan plan) =>
        string.Equals(VacationPlanOrigin.Resolve(plan), VacationPlanOrigin.BukIncorporado, StringComparison.OrdinalIgnoreCase)
        || plan.Observaciones?.StartsWith(VacationPlanOrigin.IncorporadoPrefix, StringComparison.OrdinalIgnoreCase) == true;

    private static List<PlanificacionConciliacionItemDto> BuildItems(
        int employeeId,
        IReadOnlyList<VacationPlan> plans,
        IReadOnlyList<VacationRequest> requests,
        IReadOnlyList<PlanificacionConciliacionLog> logs,
        IReadOnlySet<int> historicalRequestIds)
    {
        var result = new List<PlanificacionConciliacionItemDto>();
        var exactRequestGroups = requests
            .GroupBy(request => (request.StartDate, request.EndDate))
            .ToDictionary(group => group.Key, group => group.ToList());
        var localPlanGroups = plans
            .Where(plan => !VacationPlanOrigin.IsAutoGenerated(plan))
            .GroupBy(plan => (plan.FechaInicioPropuesta, plan.FechaFinPropuesta))
            .ToDictionary(group => group.Key, group => group.ToList());
        var splitCounts = plans
            .Where(plan => plan.ConnectId is not null)
            .GroupBy(plan => plan.ConnectId!)
            .ToDictionary(group => group.Key, group => group.Count());

        foreach (var plan in plans.Where(plan => !VacationPlanOrigin.IsAutoGenerated(plan)))
        {
            var exactRequests = exactRequestGroups.GetValueOrDefault((plan.FechaInicioPropuesta, plan.FechaFinPropuesta)) ?? [];
            var linked = plan.SolicitudId is { } linkedId
                ? requests.FirstOrDefault(request => request.VacationId == linkedId)
                : null;
            if (linked is not null
                && (linked.StartDate != plan.FechaInicioPropuesta || linked.EndDate != plan.FechaFinPropuesta))
            {
                linked = null;
            }
            var overlaps = requests
                .Where(request => request.StartDate <= plan.FechaFinPropuesta
                                  && request.EndDate >= plan.FechaInicioPropuesta)
                .OrderBy(request => request.StartDate)
                .ToList();
            var log = FindLog(logs, plan.Id, linked?.VacationId ?? exactRequests.FirstOrDefault()?.VacationId);
            var split = plan.ConnectId is not null && splitCounts.GetValueOrDefault(plan.ConnectId) > 1;

            if (linked is not null)
            {
                result.Add(Item(
                    plan, linked,
                    log is null ? PlanificacionConciliacionClasificacion.Coincide : PlanificacionConciliacionClasificacion.Resuelto,
                    requires: false, title: "Plan asociado a una solicitud de BUK",
                    detail: log is null
                        ? "Coincidencia exacta persistida en SolicitudID."
                        : "Decisión auditada: " + (log.Justificacion ?? log.Accion),
                    canAdapt: false, canKeep: false, canMatch: false, canIncorporate: false,
                    log, split));
                continue;
            }

            if (exactRequests.Count == 1)
            {
                var request = exactRequests[0];
                var localSameDates = localPlanGroups.GetValueOrDefault((plan.FechaInicioPropuesta, plan.FechaFinPropuesta)) ?? [];
                if (localSameDates.Count > 1)
                {
                    result.Add(Item(
                        plan, request, PlanificacionConciliacionClasificacion.AsociacionAmbigua,
                        requires: true,
                        title: "Varias planificaciones tienen las mismas fechas",
                        detail: "Selecciona manualmente la planificación correcta para esta solicitud.",
                        canAdapt: false, canKeep: false, canMatch: true, canIncorporate: false,
                        log, split));
                    continue;
                }

                result.Add(Item(
                    plan, request,
                    log is null ? PlanificacionConciliacionClasificacion.Coincide : PlanificacionConciliacionClasificacion.Resuelto,
                    requires: false,
                    title: "Coincide con BUK",
                    detail: "Las fechas del plan y de la solicitud son exactamente iguales.",
                    canAdapt: false, canKeep: false, canMatch: false, canIncorporate: false,
                    log, split));
                continue;
            }

            if (exactRequests.Count > 1)
            {
                foreach (var request in exactRequests)
                {
                    result.Add(Item(
                        plan, request, PlanificacionConciliacionClasificacion.AsociacionAmbigua,
                        requires: true,
                        title: "Más de una solicitud coincide",
                        detail: "Selecciona manualmente la solicitud correcta.",
                        canAdapt: false, canKeep: false, canMatch: true, canIncorporate: false,
                        log, split));
                }

                continue;
            }

            if (overlaps.Count == 1)
            {
                var request = overlaps[0];
                result.Add(Item(
                    plan, request, PlanificacionConciliacionClasificacion.Descuadre,
                    requires: true,
                    title: "Existe un descuadre de fechas",
                    detail: $"Plan: {DateText(plan.FechaInicioPropuesta, plan.FechaFinPropuesta)}. BUK: {DateText(request.StartDate, request.EndDate)}.",
                    canAdapt: IsPendingBukRequest(request.Status), canKeep: true, canMatch: false, canIncorporate: false,
                    log, split));
                continue;
            }

            if (overlaps.Count > 1)
            {
                foreach (var request in overlaps)
                {
                    result.Add(Item(
                        plan, request, PlanificacionConciliacionClasificacion.AsociacionAmbigua,
                        requires: true,
                        title: "Varias solicitudes se cruzan con el plan",
                        detail: "Selecciona la solicitud que corresponde a esta planificación.",
                        canAdapt: false, canKeep: false, canMatch: true, canIncorporate: false,
                        log, split));
                }

                continue;
            }

            result.Add(Item(
                plan, null, PlanificacionConciliacionClasificacion.PorSolicitar,
                requires: false,
                title: "Plan local sin solicitud en BUK",
                detail: "El plan sigue disponible para comunicarlo al colaborador.",
                canAdapt: false, canKeep: false, canMatch: false, canIncorporate: false,
                log, split));
        }

        // Solicitudes oficiales sin planificación local. Los espejos automáticos de Buk también
        // se muestran aquí: existen para la matriz histórica, no como plan original del jefe.
        foreach (var request in requests)
        {
            var hasLocalExact = plans.Any(plan =>
                !VacationPlanOrigin.IsAutoGenerated(plan)
                && plan.FechaInicioPropuesta == request.StartDate
                && plan.FechaFinPropuesta == request.EndDate);
            var hasLocalOverlap = plans.Any(plan =>
                !VacationPlanOrigin.IsAutoGenerated(plan)
                && plan.FechaInicioPropuesta <= request.EndDate
                && plan.FechaFinPropuesta >= request.StartDate);
            if (hasLocalExact || hasLocalOverlap) continue;

            var mirror = plans.FirstOrDefault(plan =>
                VacationPlanOrigin.IsAutoGenerated(plan)
                && plan.FechaInicioPropuesta == request.StartDate
                && plan.FechaFinPropuesta == request.EndDate);
            var log = FindLog(logs, mirror?.Id, request.VacationId);

            if (historicalRequestIds.Contains(request.VacationId))
            {
                result.Add(new PlanificacionConciliacionItemDto(
                    $"hist-{request.VacationId}",
                    PlanificacionConciliacionClasificacion.HistoricaRegularizada,
                    mirror?.Id,
                    mirror?.ConnectId,
                    mirror?.FechaInicioPropuesta,
                    mirror?.FechaFinPropuesta,
                    mirror?.DiasPropuestos ?? 0m,
                    request.VacationId,
                    request.StartDate,
                    request.EndDate,
                    request.CalendarDays,
                    request.Status,
                    0m,
                    false,
                    "Regularizada — Goce histórico",
                    "Solicitud aprobada antes del inicio del control de planificación. Se conserva como evidencia histórica y no requiere conciliación.",
                    CanAdapt: false,
                    CanKeep: false,
                    CanMatch: false,
                    CanIncorporate: false,
                    log?.Fecha,
                    log?.Accion,
                    IsSplitPart: false,
                    SplitPartCount: 1));
                continue;
            }
            var canIncorporate = IsPendingBukRequest(request.Status);
            result.Add(new PlanificacionConciliacionItemDto(
                $"req-{request.VacationId}",
                PlanificacionConciliacionClasificacion.SolicitudSinPlanificacion,
                mirror?.Id,
                mirror?.ConnectId,
                mirror?.FechaInicioPropuesta,
                mirror?.FechaFinPropuesta,
                mirror?.DiasPropuestos ?? 0m,
                request.VacationId,
                request.StartDate,
                request.EndDate,
                request.CalendarDays,
                request.Status,
                Math.Abs(request.CalendarDays - (mirror?.DiasPropuestos ?? 0m)),
                true,
                "Solicitud de BUK sin planificación local",
                canIncorporate
                    ? "La solicitud está pendiente en BUK. Revisa una distribución válida del motor antes de incorporarla."
                    : "La solicitud aprobada o con estado no pendiente requiere revisión y trazabilidad; no se alterarán movimientos existentes.",
                CanAdapt: false,
                CanKeep: false,
                CanMatch: false,
                CanIncorporate: canIncorporate,
                log?.Fecha,
                log?.Accion,
                IsSplitPart: false,
                SplitPartCount: 1));
        }

        return result
            .OrderByDescending(item => item.RequiresReview)
            .ThenBy(item => item.PlanStart ?? item.RequestStart ?? DateOnly.MaxValue)
            .ThenBy(item => item.Key)
            .ToList();
    }

    private static bool IsPendingBukRequest(string? status) =>
        string.Equals(status?.Trim(), "submitted", StringComparison.OrdinalIgnoreCase)
        || string.Equals(status?.Trim(), "pre_approved", StringComparison.OrdinalIgnoreCase);

    private static PlanificacionConciliacionItemDto Item(
        VacationPlan plan,
        VacationRequest? request,
        string classification,
        bool requires,
        string title,
        string detail,
        bool canAdapt,
        bool canKeep,
        bool canMatch,
        bool canIncorporate,
        PlanificacionConciliacionLog? log,
        bool split) => new(
            $"plan-{plan.Id}-{request?.VacationId.ToString() ?? "none"}",
            classification,
            plan.Id,
            plan.ConnectId,
            plan.FechaInicioPropuesta,
            plan.FechaFinPropuesta,
            plan.DiasPropuestos,
            request?.VacationId,
            request?.StartDate,
            request?.EndDate,
            request?.CalendarDays ?? 0m,
            request?.Status,
            request is null ? 0m : plan.DiasPropuestos - request.CalendarDays,
            requires,
            title,
            detail,
            canAdapt,
            canKeep,
            canMatch,
            canIncorporate,
            log?.Fecha,
            log?.Accion,
            split,
            split ? 2 : 1);

    private static PlanificacionConciliacionLog? FindLog(
        IReadOnlyList<PlanificacionConciliacionLog> logs,
        int? planId,
        int? vacationId) =>
        logs.FirstOrDefault(log =>
            (planId is { } pid && ContainsId(log.PlanIds, pid))
            || (vacationId is { } vid && ContainsId(log.SolicitudIds, vid)));

    private static bool ContainsId(string? csv, int id) =>
        csv?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(value => string.Equals(value, id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)) == true;

    private static bool IsClosed(VacationRequest request) =>
        ClosedStatuses.Contains((request.Status ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase);

    private static string DateText(DateOnly start, DateOnly end) =>
        $"{start:dd/MM/yyyy} al {end:dd/MM/yyyy}";

    private static object PlanEvidence(VacationPlan plan) => new
    {
        plan.Id,
        plan.EmployeeId,
        Inicio = plan.FechaInicioPropuesta,
        Fin = plan.FechaFinPropuesta,
        plan.DiasPropuestos,
        plan.Estado,
        plan.SolicitudId,
        plan.ConnectId,
        plan.UpdatedAt
    };

    private static object RequestEvidence(VacationRequest request) => new
    {
        request.VacationId,
        request.EmployeeId,
        Inicio = request.StartDate,
        Fin = request.EndDate,
        request.CalendarDays,
        request.Status,
        request.RequiereAuditoria
    };

    private static string DecisionDetail(string decision) => decision switch
    {
        PlanificacionConciliacionDecision.Adaptar => "Planificación adaptada a las fechas de BUK. La evidencia anterior quedó registrada.",
        PlanificacionConciliacionDecision.Mantener => "Descuadre mantenido. La solicitud oficial no fue modificada.",
        PlanificacionConciliacionDecision.Emparejar => "Plan y solicitud emparejados manualmente.",
        PlanificacionConciliacionDecision.Incorporar => "Solicitud incorporada a la planificación local.",
        _ => "Decisión registrada."
    };

    private async Task<PlanificacionSyncStatusDto> GetSyncStatusAsync(IbrDbContext db, CancellationToken cancellationToken)
    {
        var endpoint = await db.IntegrationEndpoints.AsNoTracking()
            .Where(row => row.Code == "vacations")
            .OrderBy(row => row.EndpointId)
            .Select(row => new { row.EndpointId, row.CronExpression, row.TimeZoneId })
            .FirstOrDefaultAsync(cancellationToken);
        if (endpoint is null) return new(false, null, null, null, null, null, "America/Lima");

        var runs = await db.IntegrationRuns.AsNoTracking()
            .Where(run => run.EndpointId == endpoint.EndpointId)
            .OrderByDescending(run => run.StartedAt)
            .Take(100)
            .ToListAsync(cancellationToken);
        var success = runs.FirstOrDefault(run => run.Status == IntegrationRunStatus.Success);
        var failure = runs.FirstOrDefault(run => run.Status == IntegrationRunStatus.Failed);
        var last = runs.FirstOrDefault();
        return new PlanificacionSyncStatusDto(
            runs.Any(run => run.Status == IntegrationRunStatus.Running),
            success?.FinishedAt ?? success?.StartedAt,
            failure?.FinishedAt ?? failure?.StartedAt,
            last?.StartedAt,
            failure?.ErrorMessage,
            endpoint.CronExpression,
            endpoint.TimeZoneId);
    }
}
