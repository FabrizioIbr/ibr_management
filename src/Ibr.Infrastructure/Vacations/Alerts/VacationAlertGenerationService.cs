using Ibr.Application.Auth;
using Ibr.Application.Portals;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Alerts;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Net;
using System.Text;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>
/// Barrido mensual de alertas. Trabaja sobre el snapshot del mes para el alcance de riesgo/devengo
/// y sobre las tablas reales para medir planificación y ejecución.
/// <para>
/// El aprobador no se guarda como una lista fija: en cada corrida se resuelve el jefe actual que
/// tenga cuenta activa y acceso al portal. Si no lo tiene, se sube por la cadena de mando. Los
/// colaboradores sin ningún aprobador válido se devuelven en <see cref="VacationAlertGenerationResult.SinAprobador"/>
/// para que el dry-run los muestre antes de habilitar envíos.
/// </para>
/// </summary>
internal sealed class VacationAlertGenerationService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    IPortalAccessService portalAccess,
    IImpersonationWriteGuard writeGuard) : IVacationAlertGenerationService
{
    private const int CompanyId = 2;

    private static readonly string[] ExecutedStatuses =
        ["submitted", "pre_approved", "approved"];

    public async Task<VacationAlertGenerationResult> GenerateAsync(
        VacationAlertGenerationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!request.DryRun)
        {
            await writeGuard.EnsureCanWriteAsync(cancellationToken);
        }

        var periodStart = new DateOnly(request.Periodo.Year, request.Periodo.Month, 1);
        var now = clock.UtcStamp();

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => employee.CompanyId == CompanyId && employee.Status == "activo")
            .Select(employee => new EmployeeRow(
                employee.EmployeeId,
                employee.FullName,
                employee.Email,
                employee.BossIdMap ?? employee.BossId))
            .ToListAsync(cancellationToken);

        var employeeById = employees.ToDictionary(employee => employee.EmployeeId);
        var employeeIds = employeeById.Keys.ToArray();

        var snapshots = await db.IndicatorSnapshots
            .AsNoTracking()
            .Where(snapshot => snapshot.Anio == (short)periodStart.Year
                               && snapshot.Mes == (byte)periodStart.Month
                               && employeeIds.Contains(snapshot.EmployeeId))
            .ToDictionaryAsync(snapshot => snapshot.EmployeeId, cancellationToken);

        // Planificación: se cuentan los planes vigentes del período o de meses futuros. No se
        // filtra por bolsa aquí porque el negocio definió "planificado" = Planificacion_Vacaciones.
        var plans = await db.VacationPlans
            .AsNoTracking()
            .Where(plan => employeeIds.Contains(plan.EmployeeId)
                           && plan.FechaFinPropuesta >= periodStart)
            .Select(plan => new { plan.EmployeeId, plan.DiasPropuestos })
            .ToListAsync(cancellationToken);

        var plannedByEmployee = plans
            .GroupBy(plan => plan.EmployeeId)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(plan => Math.Max(0m, plan.DiasPropuestos)));

        // Ejecución: una solicitud enviada/pre-aprobada/aprobada ya cuenta. Se excluyen las
        // solicitudes históricas del corte y las que Buk reportó como borradas.
        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => employeeIds.Contains(request.EmployeeId)
                              && request.EndDate >= periodStart
                              && request.RequiereAuditoria != true
                              && request.EstadoMapeo != VacationRequestMapeoEstado.Corte)
            .Select(request => new
            {
                request.EmployeeId,
                request.Status,
                request.StartDate,
                request.EndDate,
                request.CalendarDays
            })
            .ToListAsync(cancellationToken);

        var executedByEmployee = requests
            .Where(request => ExecutedStatuses.Contains(request.Status, StringComparer.OrdinalIgnoreCase))
            .GroupBy(request => request.EmployeeId)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(request => CalendarDays(
                    request.StartDate < periodStart ? periodStart : request.StartDate,
                    request.EndDate)));

        var appUsers = await db.AppUsers
            .AsNoTracking()
            .Where(user => user.IsActive == true
                           && user.EmployeeId != null
                           && !string.IsNullOrWhiteSpace(user.EmailCorporativo))
            .Select(user => new AppUserRow(user.UserId, user.EmployeeId!.Value, user.EmailCorporativo!))
            .ToListAsync(cancellationToken);

        var appUserByEmployee = appUsers
            .GroupBy(user => user.EmployeeId)
            .ToDictionary(group => group.Key, group => group.OrderBy(user => user.UserId).First());

        var accessCache = new Dictionary<int, bool>();
        var unresolved = new List<VacationAlertUnresolved>();
        var candidates = new List<EmployeeCandidate>();

        foreach (var employee in employees)
        {
            if (!snapshots.TryGetValue(employee.EmployeeId, out var snapshot)) continue;

            var risk = Math.Max(0m, snapshot.DiasNecesarios);
            var devengo = Math.Max(0m, snapshot.DiasNecesariosDevengo);
            if (risk <= 0m && devengo <= 0m) continue;

            var approver = await ResolveApproverAsync(
                employee.BossId,
                employeeById,
                appUserByEmployee,
                accessCache,
                cancellationToken);

            if (approver is null)
            {
                unresolved.Add(new VacationAlertUnresolved(
                    employee.EmployeeId,
                    employee.FullName,
                    risk,
                    devengo,
                    "Sin jefe activo con cuenta y acceso al portal de vacaciones."));
                continue;
            }

            candidates.Add(new EmployeeCandidate(
                employee,
                approver,
                risk,
                devengo,
                plannedByEmployee.GetValueOrDefault(employee.EmployeeId),
                executedByEmployee.GetValueOrDefault(employee.EmployeeId)));
        }

        var existing = (await db.VacationAlerts
                .AsNoTracking()
                .Where(alert => alert.Periodo == periodStart)
                .Select(alert => new { alert.Tipo, alert.AprobadorEmployeeId })
                .ToListAsync(cancellationToken))
            .Select(alert => (alert.Tipo, alert.AprobadorEmployeeId))
            .ToHashSet();

        var previews = new List<VacationAlertPreview>();
        var created = 0;
        var existingCount = 0;
        var detailsCreated = 0;
        var notificationsCreated = 0;

        foreach (var group in candidates.GroupBy(candidate => candidate.Approver.EmployeeId))
        {
            var groupItems = group.ToList();
            var hasRisk = groupItems.Any(item => item.DiasRiesgo > 0m);
            var tipo = hasRisk ? VacationAlertType.Riesgo : VacationAlertType.Devengo;

            // Si hay riesgo, el correo incluye también el devengo del equipo como sección de
            // revisión. Si no hay riesgo, la alerta es exclusivamente de devengo.
            var included = hasRisk
                ? groupItems
                : groupItems.Where(item => item.DiasDevengo > 0m).ToList();

            if (included.Count == 0) continue;

            var details = included
                .OrderByDescending(item => item.DiasRiesgo)
                .ThenBy(item => item.Employee.FullName, StringComparer.CurrentCultureIgnoreCase)
                .Select(BuildDetail)
                .ToList();

            var riskTotal = details.Sum(detail => detail.DiasRiesgo);
            var devengoTotal = details.Sum(detail => detail.DiasDevengo);
            var plannedTotal = details.Sum(detail => detail.DiasPlanificados);
            var executedTotal = details.Sum(detail => detail.DiasEjecutados);
            var duePlan = periodStart.AddDays(hasRisk ? 10 : 15);
            var dueExecution = duePlan.AddDays(hasRisk ? 5 : 10);
            var subject = BuildSubject(tipo, periodStart);
            var body = BuildBody(
                groupItems[0].Approver,
                tipo,
                periodStart,
                duePlan,
                dueExecution,
                details,
                riskTotal,
                devengoTotal);

            var alreadyExists = existing.Contains((tipo, group.Key));
            if (alreadyExists) existingCount++;

            previews.Add(new VacationAlertPreview(
                tipo,
                group.Key,
                groupItems[0].Approver.FullName,
                groupItems[0].Approver.Email,
                null,
                riskTotal,
                plannedTotal,
                executedTotal,
                devengoTotal,
                periodStart,
                duePlan,
                dueExecution,
                subject,
                details));

            if (alreadyExists) continue;

            if (request.DryRun)
            {
                created++;
                detailsCreated += details.Count;
                notificationsCreated++;
                continue;
            }

            var alert = new VacationAlert
            {
                Periodo = periodStart,
                Tipo = tipo,
                AprobadorEmployeeId = group.Key,
                AprobadorEmail = groupItems[0].Approver.Email,
                AprobadorOriginalEmployeeId = group.Key,
                AprobadorDesdeEl = now,
                GerenteEmployeeId = await ResolveGerenteAsync(
                    group.Key,
                    employeeById,
                    appUserByEmployee,
                    accessCache,
                    cancellationToken),
                Etapa = VacationAlertStage.Planificacion,
                Estado = VacationAlertState.Abierta,
                DiasRiesgoTotal = riskTotal,
                DiasPlanificados = plannedTotal,
                DiasEjecutados = executedTotal,
                DiasDevengoTotal = devengoTotal,
                FechaInicio = periodStart,
                FechaVencePlan = duePlan,
                FechaVenceEjecucion = dueExecution,
                CreatedAt = now,
                UpdatedAt = now
            };

            foreach (var detail in details)
            {
                alert.Detalles.Add(new VacationAlertDetail
                {
                    EmployeeId = detail.EmployeeId,
                    BossEmployeeIdActual = detail.BossEmployeeIdActual,
                    Clasificacion = detail.Clasificacion,
                    DiasRiesgo = detail.DiasRiesgo,
                    DiasDevengo = detail.DiasDevengo,
                    DiasPlanificados = detail.DiasPlanificados,
                    DiasEjecutados = detail.DiasEjecutados,
                    Estado = detail.Estado,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }

            alert.Notificaciones.Add(new VacationAlertNotification
            {
                TipoEvento = VacationAlertNotificationEvent.Inicial,
                Destinatario = groupItems[0].Approver.Email!,
                Asunto = subject,
                CuerpoHtml = body,
                Estado = VacationAlertNotificationState.Pendiente,
                ProgramadaEl = now,
                Intentos = 0,
                ClaveIdempotencia = BuildIdempotencyKey(periodStart, tipo, group.Key),
                CreatedAt = now
            });

            db.VacationAlerts.Add(alert);
            created++;
            detailsCreated += details.Count;
            notificationsCreated++;
        }

        if (!request.DryRun && db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return new VacationAlertGenerationResult(
            periodStart,
            request.DryRun,
            created,
            existingCount,
            detailsCreated,
            notificationsCreated,
            previews,
            unresolved);
    }

    private async Task<ApproverRow?> ResolveApproverAsync(
        int? startingEmployeeId,
        IReadOnlyDictionary<int, EmployeeRow> employees,
        IReadOnlyDictionary<int, AppUserRow> appUserByEmployee,
        Dictionary<int, bool> accessCache,
        CancellationToken cancellationToken)
    {
        var visited = new HashSet<int>();
        var current = startingEmployeeId;

        while (current is { } employeeId && visited.Add(employeeId))
        {
            if (!employees.TryGetValue(employeeId, out var employee))
            {
                return null;
            }

            if (appUserByEmployee.TryGetValue(employeeId, out var appUser))
            {
                if (!accessCache.TryGetValue(appUser.UserId, out var hasAccess))
                {
                    hasAccess = await portalAccess.CanAccessAsync(
                        appUser.UserId,
                        PortalArea.ControlVacaciones,
                        cancellationToken);
                    accessCache[appUser.UserId] = hasAccess;
                }

                if (hasAccess)
                {
                    return new ApproverRow(employee.EmployeeId, employee.FullName, appUser.Email);
                }
            }

            current = employee.BossId;
        }

        return null;
    }

    private async Task<int?> ResolveGerenteAsync(
        int approverEmployeeId,
        IReadOnlyDictionary<int, EmployeeRow> employees,
        IReadOnlyDictionary<int, AppUserRow> appUserByEmployee,
        Dictionary<int, bool> accessCache,
        CancellationToken cancellationToken)
    {
        if (!employees.TryGetValue(approverEmployeeId, out var approver))
        {
            return null;
        }

        var manager = await ResolveApproverAsync(
            approver.BossId,
            employees,
            appUserByEmployee,
            accessCache,
            cancellationToken);
        return manager?.EmployeeId;
    }

    private static VacationAlertDetailPreview BuildDetail(EmployeeCandidate candidate)
    {
        var employee = candidate.Employee;
        var state = candidate.DiasRiesgo <= 0m
            ? VacationAlertDetailState.Devengo
            : candidate.DiasEjecutados >= candidate.DiasRiesgo
                ? VacationAlertDetailState.Ejecutado
                : candidate.DiasPlanificados >= candidate.DiasRiesgo
                    ? VacationAlertDetailState.Planificado
                    : candidate.DiasPlanificados > 0m || candidate.DiasEjecutados > 0m
                        ? VacationAlertDetailState.Parcial
                        : VacationAlertDetailState.Pendiente;

        return new VacationAlertDetailPreview(
            employee.EmployeeId,
            employee.FullName,
            employee.BossId,
            candidate.DiasRiesgo > 0m ? "Riesgo" : "Devengo",
            candidate.DiasRiesgo,
            candidate.DiasDevengo,
            candidate.DiasPlanificados,
            candidate.DiasEjecutados,
            state);
    }

    private static string BuildIdempotencyKey(DateOnly period, string type, int approverEmployeeId) =>
        $"vacaciones-alerta:{period:yyyyMMdd}:{type}:{approverEmployeeId}:inicial";

    private static string BuildSubject(string type, DateOnly period)
    {
        var culture = CultureInfo.GetCultureInfo("es-PE");
        var month = period.ToString("MMMM yyyy", culture);
        if (month.Length > 0) month = char.ToUpper(month[0], culture) + month[1..];
        return $"[Vacaciones] Alerta de {type.ToLowerInvariant()} - {month}";
    }

    private static string BuildBody(
        ApproverRow approver,
        string type,
        DateOnly period,
        DateOnly duePlan,
        DateOnly dueExecution,
        IReadOnlyList<VacationAlertDetailPreview> details,
        decimal riskTotal,
        decimal devengoTotal)
    {
        var culture = CultureInfo.GetCultureInfo("es-PE");
        var month = period.ToString("MMMM yyyy", culture);
        if (month.Length > 0) month = char.ToUpper(month[0], culture) + month[1..];

        var body = new StringBuilder();
        body.Append("<!doctype html><html><body style=\"font-family:Segoe UI,Arial,sans-serif;color:#1e293b\">");
        body.Append("<div style=\"max-width:900px;margin:0 auto;padding:20px\">");
        body.Append("<h2 style=\"margin:0 0 8px\">Alerta de vacaciones - ");
        body.Append(WebUtility.HtmlEncode(month));
        body.Append("</h2><p style=\"margin:0 0 16px\">Hola ");
        body.Append(WebUtility.HtmlEncode(approver.FullName));
        body.Append(", revisa la siguiente matriz de tu equipo.</p>");

        body.Append("<p style=\"margin:0 0 16px;padding:12px;background:#f8fafc;border:1px solid #e2e8f0;border-radius:8px\">");
        body.Append("<strong>Tipo:</strong> ");
        body.Append(WebUtility.HtmlEncode(type));
        body.Append(" &nbsp;|&nbsp; <strong>Riesgo:</strong> ");
        body.Append(FormatDays(riskTotal));
        body.Append(" d &nbsp;|&nbsp; <strong>Devengo:</strong> ");
        body.Append(FormatDays(devengoTotal));
        body.Append(" d<br><strong>Plazo de planificación:</strong> ");
        body.Append(WebUtility.HtmlEncode(duePlan.ToString("dd/MM/yyyy", culture)));
        body.Append(" &nbsp;|&nbsp; <strong>Plazo de ejecución en Buk:</strong> ");
        body.Append(WebUtility.HtmlEncode(dueExecution.ToString("dd/MM/yyyy", culture)));
        body.Append("</p>");

        body.Append("<table style=\"width:100%;border-collapse:collapse;font-size:13px\">");
        body.Append("<thead><tr style=\"background:#eef2ff;text-align:left\">");
        body.Append("<th style=\"padding:8px;border-bottom:1px solid #cbd5e1\">Colaborador</th>");
        body.Append("<th style=\"padding:8px;border-bottom:1px solid #cbd5e1\">Riesgo</th>");
        body.Append("<th style=\"padding:8px;border-bottom:1px solid #cbd5e1\">Devengo</th>");
        body.Append("<th style=\"padding:8px;border-bottom:1px solid #cbd5e1\">Planificado</th>");
        body.Append("<th style=\"padding:8px;border-bottom:1px solid #cbd5e1\">Ejecutado</th>");
        body.Append("<th style=\"padding:8px;border-bottom:1px solid #cbd5e1\">Estado</th>");
        body.Append("</tr></thead><tbody>");

        foreach (var detail in details)
        {
            body.Append("<tr>");
            body.Append("<td style=\"padding:8px;border-bottom:1px solid #f1f5f9\">");
            body.Append(WebUtility.HtmlEncode(detail.EmployeeNombre));
            body.Append("</td>");
            body.Append("<td style=\"padding:8px;border-bottom:1px solid #f1f5f9\">");
            body.Append(FormatDays(detail.DiasRiesgo));
            body.Append("</td>");
            body.Append("<td style=\"padding:8px;border-bottom:1px solid #f1f5f9\">");
            body.Append(FormatDays(detail.DiasDevengo));
            body.Append("</td>");
            body.Append("<td style=\"padding:8px;border-bottom:1px solid #f1f5f9\">");
            body.Append(FormatDays(detail.DiasPlanificados));
            body.Append("</td>");
            body.Append("<td style=\"padding:8px;border-bottom:1px solid #f1f5f9\">");
            body.Append(FormatDays(detail.DiasEjecutados));
            body.Append("</td>");
            body.Append("<td style=\"padding:8px;border-bottom:1px solid #f1f5f9\">");
            body.Append(WebUtility.HtmlEncode(detail.Estado));
            body.Append("</td></tr>");
        }

        body.Append("</tbody></table>");
        body.Append("<p style=\"margin:18px 0 0;font-size:12px;color:#64748b\">");
        body.Append("Este correo fue generado automáticamente por IBR Management. Ingresa al portal de Control de Vacaciones para revisar y planificar.");
        body.Append("</p></div></body></html>");
        return body.ToString();
    }

    private static string FormatDays(decimal value) =>
        value.ToString("0.##", CultureInfo.GetCultureInfo("es-PE"));

    private static decimal CalendarDays(DateOnly start, DateOnly end) =>
        end < start ? 0m : end.DayNumber - start.DayNumber + 1;

    private sealed record EmployeeRow(int EmployeeId, string FullName, string Email, int? BossId);

    private sealed record AppUserRow(int UserId, int EmployeeId, string Email);

    private sealed record ApproverRow(int EmployeeId, string FullName, string? Email);

    private sealed record EmployeeCandidate(
        EmployeeRow Employee,
        ApproverRow Approver,
        decimal DiasRiesgo,
        decimal DiasDevengo,
        decimal DiasPlanificados,
        decimal DiasEjecutados);
}
