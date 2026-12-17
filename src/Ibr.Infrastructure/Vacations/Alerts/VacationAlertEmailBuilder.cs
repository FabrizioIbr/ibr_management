using System.Globalization;
using System.Net;
using System.Text;
using Ibr.Application.Vacations.Alerts;
using Ibr.Application.Vacations.ManagementGoals;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>Plantilla HTML ejecutiva y compacta para informe inicial, recordatorios y simulación.</summary>
internal static class VacationAlertEmailBuilder
{
    private const int MaxPriorityCases = 5;
    private const int MaxActionRows = 5;

    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("es-PE");

    public static (string Subject, string Body) Build(
        string approverName,
        DateOnly period,
        DateOnly reportDate,
        DateOnly planningDeadline,
        DateOnly registryDeadline,
        IReadOnlyList<VacationAlertEmployeeReport> collaborators,
        IReadOnlyList<VacationAlertBlockedReport> blocked,
        decimal riskTotal,
        decimal plannedTotal,
        decimal registeredTotal,
        decimal approvedTotal,
        decimal coverageTotal,
        bool esPrueba,
        string? testRecipient,
        bool esRecordatorio = false,
        string? notaAdicional = null,
        string portalUrl = "",
        VacationManagementGoalResult? managementGoal = null,
        bool adaptationPeriodActive = false,
        DateOnly adaptationPeriodEnd = default,
        DateOnly? generatedAt = null,
        IReadOnlyList<VacationAlertCoverageReport>? managedCoverage = null,
        bool includeActionDetails = false)
    {
        var subjectPrefix = esPrueba ? "[SIMULACIÓN] " : string.Empty;
        var messageType = esRecordatorio ? "Recordatorio de gestión" : "Informe de gestión";
        var subject = $"{subjectPrefix}[Vacaciones] {messageType} · {MonthLabel(period)}";

        var officialAvailable = blocked.Count == 0 && collaborators.Count > 0
            && collaborators.All(item => item.NecesidadTrimestral is not null);

        decimal officialNeed = 0m;
        decimal officialCoverage = 0m;
        decimal officialPlanned = 0m;
        decimal officialRequested = 0m;
        decimal officialTaken = 0m;
        decimal toPlan;

        if (officialAvailable)
        {
            officialNeed = collaborators.Sum(item => item.NecesidadTrimestral!.Necesidad);
            officialCoverage = collaborators.Sum(item => item.NecesidadTrimestral!.Cobertura);
            officialPlanned = collaborators.Sum(item => item.NecesidadTrimestral!.Planificado);
            officialRequested = collaborators.Sum(item => item.NecesidadTrimestral!.SolicitadoBuk);
            officialTaken = collaborators.Sum(item => item.NecesidadTrimestral!.Ejecutado);
            toPlan = Math.Max(0m, officialNeed - officialCoverage);
        }
        else
        {
            toPlan = collaborators.Sum(item => item.Risk.DiasPendientes);
        }

        var actionRows = collaborators
            .SelectMany(employee => employee.Acciones.Select(action => new ActionRow(employee, action)))
            .ToList();
        var outOfDateCount = actionRows.Count(row => ActionBucket(row.Action) == ActionBucketKind.OutOfDate);
        var reviewCount = actionRows.Count(row => ActionBucket(row.Action) == ActionBucketKind.Review);
        var pendingApprovalCount = actionRows.Count(row => ActionBucket(row.Action) == ActionBucketKind.PendingApproval);
        var pendingPlanCount = actionRows.Count(row => ActionBucket(row.Action) == ActionBucketKind.PendingPlan);
        var openIncidents = outOfDateCount + reviewCount + pendingApprovalCount + pendingPlanCount;

        var baseUrl = ResolveBaseUrl(portalUrl);
        var dashboardUrl = baseUrl + "/control-vacaciones/dashboard";
        var planningUrl = baseUrl + "/control-vacaciones/planificacion";
        var needsPlanning = toPlan > 0m || collaborators.Any(item => item.Risk.DiasPendientes > 0m)
            || actionRows.Any(row => ActionBucket(row.Action) == ActionBucketKind.PendingPlan);
        var needsIncidentAction = openIncidents > 0 || blocked.Count > 0;

        var body = new StringBuilder();
        body.Append("<!doctype html><html lang=\"es\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><style>@import url('https://fonts.googleapis.com/css2?family=Montserrat:wght@400;500;600;700&display=swap');\n@media only screen and (max-width:600px){.email-shell{width:100%!important;max-width:100%!important;table-layout:fixed!important}.email-shell>tbody>tr>td{padding-left:12px!important;padding-right:12px!important}.email-shell table{max-width:100%!important;table-layout:fixed!important}.header-layout{table-layout:fixed!important;width:100%!important}.header-layout tr{display:block!important}.header-layout td{display:block!important;width:100%!important;max-width:100%!important;padding:0!important}.header-layout td:first-child{padding-bottom:8px!important}.header-layout td:first-child img{width:48px!important;height:48px!important}.email-shell td{max-width:100%!important;overflow-wrap:anywhere!important;word-break:break-word!important}.metric-card{display:block!important;width:100%!important;box-sizing:border-box!important;padding:0 0 8px!important}.risk-snapshot-row{display:block!important}.risk-card{display:inline-block!important;width:48%!important;box-sizing:border-box!important;vertical-align:top!important}.risk-card-inner{width:100%!important}.incident-count-row{display:block!important}.incident-count{display:inline-block!important;width:48%!important;box-sizing:border-box!important;vertical-align:top!important}.priority-head{display:none!important}.priority-table{width:100%!important;table-layout:fixed!important}.priority-row{display:block!important;padding:7px 10px!important;border-bottom:1px solid #dbe3f0!important}.priority-cell{display:block!important;width:100%!important;box-sizing:border-box!important;padding:3px 0!important;text-align:left!important;border:0!important}.mobile-label{display:inline!important}.cycle-meta{display:block!important;line-height:1.6!important}.progress-title,.progress-detail{display:block!important;width:100%!important;text-align:left!important}.cta-item{display:block!important;width:100%!important;padding-bottom:8px!important}}</style></head>");
        body.Append("<body style=\"margin:0;padding:0;background:#f5f7fb;font-family:Montserrat,Arial,sans-serif;color:#263348;font-size:15px;line-height:1.5\">");
        body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"background:#f5f7fb\"><tr><td align=\"center\" style=\"padding:18px 0\">");
        body.Append("<!--[if mso]><table role=\"presentation\" width=\"800\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\"><tr><td><![endif]-->");
        body.Append("<table role=\"presentation\" class=\"email-shell\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"width:100%;max-width:800px;background:#ffffff;border-collapse:collapse;font-family:Montserrat,Arial,sans-serif;font-size:15px;color:#263348\">");

        AppendHeader(body, approverName, period, reportDate, planningDeadline, registryDeadline,
            esPrueba, testRecipient, esRecordatorio, notaAdicional, generatedAt ?? reportDate);
        AppendManagementGoal(body, managementGoal, collaborators, managedCoverage);
        AppendRequiredPlanningTable(body, managementGoal);
        AppendAdaptationPolicy(body, adaptationPeriodActive, adaptationPeriodEnd);
        AppendCycleObjectives(body, planningDeadline, registryDeadline);
        AppendQuarterlyCompliance(body, officialAvailable, officialNeed, officialCoverage,
            officialPlanned, officialRequested, officialTaken);
        AppendOtherSituations(body, openIncidents, outOfDateCount, reviewCount,
            pendingApprovalCount, pendingPlanCount, planningUrl, needsIncidentAction, managementGoal, actionRows);
        if (includeActionDetails)
        {
            AppendActionDetails(body, actionRows);
            AppendHierarchyFollowUps(body, collaborators);
        }
        AppendCallsToAction(body, dashboardUrl, planningUrl, needsPlanning);
        AppendFooter(body, blocked);

        body.Append("</table><!--[if mso]></td></tr></table><![endif]--></td></tr></table></body></html>");
        return (subject, body.ToString());
    }

    private static void AppendManagementGoal(
        StringBuilder body,
        VacationManagementGoalResult? goal,
        IReadOnlyList<VacationAlertEmployeeReport> collaborators,
        IReadOnlyList<VacationAlertCoverageReport>? managedCoverage)
    {
        body.Append("<tr><td style=\"padding:12px 24px 0\"><h3 style=\"margin:0 0 6px;color:#173b89;font-size:18px\">¿Cuánto tengo gestionado actualmente?</h3></td></tr>");
        body.Append("<tr><td style=\"padding:12px 24px 6px\"><table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" style=\"border-collapse:collapse;background:#f3f6ff;border:1px solid #dce5f6;border-radius:10px\"><tr><td style=\"padding:14px 16px\">");
        body.Append("<h3 style=\"margin:0 0 6px;color:#173b89;font-size:18px\">¿Cuántos días debo planificar?</h3>");
        if (goal is null)
        {
            body.Append("<p style=\"margin:0;color:#7a3151\">El objetivo no está disponible para este ciclo. Revisa la configuración y las validaciones del informe antes de definir la planificación.</p>");
            body.Append("</td></tr></table></td></tr>");
            return;
        }

        body.Append($"<p style=\"margin:0 0 10px;color:#52627a\">Ciclo de planificación: {MonthLabel(goal.PlanningStart)} a {MonthLabel(goal.PlanningEnd)}.</p>");
        body.Append($"<p style=\"margin:0 0 10px;padding:12px 14px;background:#ffffff;border-left:4px solid #173b89;color:#173b89\"><strong style=\"font-size:30px\">{VacationAlertPresentation.DayCount(goal.PendingPlanningDays)}</strong><span style=\"display:block;color:#52627a;font-size:12px\">es lo que necesitas planificar en este ciclo</span></p>");
        body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\"><tr>");
        foreach (var category in VacationAlertPresentation.RequiredCategories(goal))
        {
            var (label, explanation) = category.Label switch
            {
                "Prioridad crítica" => ("Vacaciones urgentes", "Atiende primero las vacaciones vencidas o próximas a vencer."),
                "Prevención obligatoria" => ("Vacaciones preventivas", "Anticípate a los próximos vencimientos."),
                "Gestión adicional" => ("Vacaciones adicionales", "Distribuye estos días entre los colaboradores elegibles con saldo disponible para alcanzar el objetivo del equipo."),
                _ => (category.Label, string.Empty)
            };
            AppendGoalMetric(body, label, VacationAlertPresentation.DayCount(category.Days), explanation);
        }
        body.Append("</tr></table>");
        body.Append("</td></tr></table></td></tr>");

        body.Append("<tr><td style=\"padding:4px 24px 8px\"><table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" style=\"border-collapse:collapse;background:#f8fafc;border:1px solid #e1e7f1;border-radius:8px\"><tr><td style=\"padding:11px 14px\">");
        body.Append("<h3 style=\"margin:0 0 4px;color:#173b89;font-size:15px\">¿Qué vacaciones ya tengo programadas?</h3>");
        var managedDays = goal.TotalEligibleCoverageDays;
        var pendingDays = goal.PendingPlanningDays;
        body.Append($"<p style=\"margin:0 0 4px;color:#173b89;font-size:13px\"><strong>Total gestionado: {VacationAlertPresentation.DayCount(managedDays)}</strong></p>");
        body.Append("<p style=\"margin:0;color:#52627a;font-size:12px\">Tu equipo ya tiene estos días gestionados. No necesitas volver a planificar estos días.</p>");
        var names = collaborators.ToDictionary(item => item.EmployeeId, item => item.FullName);
        var coverageItems = managedCoverage ?? goal.Coverage
            .Where(item => item.DaysWithinPlanningHorizon > 0m)
            .Select(item => new VacationAlertCoverageReport(item.EmployeeId,
                names.GetValueOrDefault(item.EmployeeId) ?? $"Colaborador {item.EmployeeId}",
                item.StartDate, item.EndDate, item.DaysWithinPlanningHorizon)).ToList();
        var coverageByEmployee = coverageItems
            .GroupBy(item => new { item.EmployeeId, item.FullName })
            .Select(group => new { group.Key.EmployeeId, group.Key.FullName, Days = group.Sum(item => item.Days) })
            .OrderByDescending(item => item.Days).ThenBy(item => item.EmployeeId).ToList();
        if (coverageByEmployee.Count > 0)
        {
            body.Append("<ul style=\"margin:7px 0 0;padding-left:18px;color:#52627a;font-size:12px\">");
            foreach (var item in coverageByEmployee)
                body.Append("<li>").Append(WebUtility.HtmlEncode(item.FullName))
                    .Append(": ").Append(VacationAlertPresentation.DayCount(item.Days)).Append("</li>");
            body.Append("</ul>");
        }
        body.Append("<p style=\"margin:8px 0 0;color:#52627a;font-size:12px\"><strong>")
            .Append(pendingDays > 0m
                ? $"Recuerda: todavía necesitas planificar {VacationAlertPresentation.DayCount(pendingDays)} más."
                : "Recuerda: ya no necesitas planificar más días en este ciclo.")
            .Append("</strong></p>");
        body.Append("</td></tr></table></td></tr>");
    }

    private static void AppendGoalMetric(StringBuilder body, string label, string value, string explanation) =>
        body.Append($"<td width=\"33%\" style=\"padding:7px 8px;background:#ffffff;border:1px solid #e1e7f1;border-radius:8px;vertical-align:top\"><span style=\"display:block;color:#64748b;font-size:12px\">{WebUtility.HtmlEncode(label)}</span><strong style=\"display:block;color:#173b89;font-size:19px\">{value}</strong><span style=\"display:block;margin-top:4px;color:#52627a;font-size:11px\">{WebUtility.HtmlEncode(explanation)}</span></td>");

    private static void AppendRequiredPlanningTable(StringBuilder body, VacationManagementGoalResult? goal)
    {
        body.Append("<tr><td style=\"padding:8px 24px 6px\"><h3 style=\"margin:0 0 8px;color:#173b89;font-size:17px\">¿A quién debo planificar?</h3>");
        body.Append("<p style=\"margin:0 0 8px;color:#536784;font-size:11px\">Los saldos más antiguos se priorizan primero.</p>");
        if (goal is null)
        {
            body.Append("<p style=\"margin:0;color:#536784;font-size:12px\">La lista de planificación estará disponible cuando se pueda determinar el objetivo de gestión del ciclo.</p></td></tr>");
            return;
        }
        if (goal.AdditionalNonPriorityDays > 0m)
        {
            if (HasRecommendationFollowUpOverlap(goal))
                body.Append("<p style=\"margin:0 0 8px;color:#536784;font-size:12px\">Si una persona sugerida también aparece en próximos vencimientos, se trata de los mismos saldos; no son días adicionales.</p>");
        }
        body.Append("<table role=\"presentation\" class=\"priority-table\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" style=\"border-collapse:collapse;border:1px solid #dbe3f0\"><tr style=\"background:#f6f8fc\"><th align=\"left\" style=\"padding:8px\">Colaborador</th><th align=\"left\" style=\"padding:8px\">Prioridad</th><th align=\"right\" style=\"padding:8px\">Días</th><th align=\"right\" style=\"padding:8px\">Vencimiento</th></tr>");
        var rows = VacationAlertPresentation.RequiredPlanning(goal);
        foreach (var row in rows)
        {
            body.Append("<tr><td style=\"padding:8px;border-top:1px solid #eef1f6;color:#173b89;font-size:12px\">")
                .Append(WebUtility.HtmlEncode(row.Collaborator)).Append("</td><td style=\"padding:8px;border-top:1px solid #eef1f6;font-size:12px\">")
                .Append(WebUtility.HtmlEncode(row.Priority)).Append("</td><td align=\"right\" style=\"padding:8px;border-top:1px solid #eef1f6;font-size:12px\">")
                .Append(Days(row.Days)).Append("</td><td align=\"right\" style=\"padding:8px;border-top:1px solid #eef1f6;font-size:12px\">")
                .Append(row.DueDate?.ToString("dd/MM/yyyy", Culture) ?? "—").Append("</td></tr>");
        }
        body.Append("<tr style=\"background:#f6f8fc;font-weight:700\"><td colspan=\"2\" style=\"padding:8px\">Total requerido en el ciclo</td><td align=\"right\" style=\"padding:8px\">")
            .Append(VacationAlertPresentation.DayCount(goal.PendingPlanningDays)).Append("</td><td></td></tr></table></td></tr>");
    }

    private static bool HasRecommendationFollowUpOverlap(VacationManagementGoalResult goal)
    {
        var followUpEmployeeIds = goal.FollowUpNeeds.Select(item => item.EmployeeId).ToHashSet();
        return goal.AdditionalRecommendations.Any(item => followUpEmployeeIds.Contains(item.EmployeeId));
    }

    private static void AppendAdaptationPolicy(StringBuilder body, bool active, DateOnly end)
    {
        body.Append("<tr><td style=\"padding:8px 24px 6px\"><h3 style=\"margin:0 0 6px;color:#173b89;font-size:16px\">¿Puedo planificar después del vencimiento?</h3>");
        if (active)
        {
            body.Append($"<p style=\"margin:0;padding:11px 13px;background:#fff7e6;border-left:4px solid #a15c07;color:#6b4b16;font-size:13px\">Durante la adaptación a iBr EKOS, hasta el {end.ToString("dd/MM/yyyy", Culture)}, puedes programar excepcionalmente vacaciones después de su fecha de vencimiento para facilitar su regularización. La flexibilidad es temporal, conserva la fecha original y la condición de vencidos, y no amplía los plazos legales.</p>");
        }
        else
        {
            body.Append("<p style=\"margin:0;padding:11px 13px;background:#f6f8fc;border-left:4px solid #173b89;color:#52627a;font-size:13px\">Programa las vacaciones por vencer antes de su fecha de vencimiento.</p>");
        }
        body.Append("</td></tr>");
    }

    private static void AppendCycleObjectives(StringBuilder body, DateOnly planningDeadline, DateOnly registryDeadline)
    {
        body.Append("<tr><td style=\"padding:8px 24px 6px\"><h3 style=\"margin:0 0 8px;color:#173b89;font-size:17px\">¿Hasta cuándo tengo plazo?</h3><table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\"><tr>");
        AppendMilestone(body, $"Día {planningDeadline.Day}", "Completa la planificación requerida", planningDeadline);
        AppendMilestone(body, $"Día {registryDeadline.Day}", "Completa el registro y las aprobaciones en Buk", registryDeadline);
        body.Append("</tr></table></td></tr>");
    }

    private static void AppendMilestone(StringBuilder body, string day, string text, DateOnly date) =>
        body.Append("<td width=\"50%\" valign=\"top\" style=\"padding:10px;background:#eef4ff;border-top:3px solid #173b89\"><strong style=\"display:block;color:#173b89;font-size:18px\">")
            .Append(WebUtility.HtmlEncode(day)).Append("</strong><span style=\"display:block;color:#263348;font-size:12px\">")
            .Append(WebUtility.HtmlEncode(text)).Append("</span><span style=\"display:block;color:#64748b;font-size:11px\">")
            .Append(date.ToString("dd/MM/yyyy", Culture)).Append("</span></td>");

    private static void AppendQuarterlyCompliance(StringBuilder body, bool available, decimal need,
        decimal coverage, decimal planned, decimal requested, decimal taken)
    {
        body.Append("<tr><td style=\"padding:10px 24px 6px\"><h3 style=\"margin:0 0 6px;color:#173b89;font-size:17px\">¿Cómo va mi cumplimiento trimestral?</h3>");
        if (!available)
        {
            body.Append("<p style=\"margin:0;color:#536784;font-size:12px\">Los indicadores oficiales del trimestre aún no están disponibles para todo el alcance.</p></td></tr>");
            return;
        }

        body.Append($"<p style=\"margin:0 0 8px;color:#536784;font-size:12px\">Necesidad crítica del trimestre: <strong>{VacationAlertPresentation.DayCount(need)}</strong> · Cubiertos: <strong>{VacationAlertPresentation.DayCount(coverage)}</strong> · Pendiente del indicador: <strong>{VacationAlertPresentation.DayCount(Math.Max(0m, need - coverage))}</strong></p>");
        AppendQuarterlyProgress(body, "Planificación", planned, need);
        AppendQuarterlyProgress(body, "Registro Buk", requested, need);
        AppendQuarterlyProgress(body, "Goce efectivo", taken, need);
        body.Append("<p style=\"margin:7px 0 0;color:#536784;font-size:11px\">Estos indicadores miden el avance de la necesidad crítica trimestral. No representan días adicionales a la planificación requerida.</p></td></tr>");
    }

    private static void AppendQuarterlyProgress(StringBuilder body, string label, decimal value, decimal target)
    {
        var percent = target <= 0m ? 0 : (int)Math.Clamp(decimal.Round(value / target * 100m, 0, MidpointRounding.AwayFromZero), 0m, 100m);
        body.Append("<div style=\"padding:5px 0\"><table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\"><tr><td style=\"font-size:12px;color:#263348\">")
            .Append(WebUtility.HtmlEncode(label)).Append("</td><td align=\"right\" style=\"font-size:12px;color:#536784\">")
            .Append(Days(value)).Append(" de ").Append(VacationAlertPresentation.DayCount(target)).Append(" · ").Append(percent).Append("%</td></tr></table>");
        AppendProgressBar(body, percent);
        body.Append("</div>");
    }

    private static void AppendOtherSituations(StringBuilder body, int open, int outOfDate, int review,
        int pendingApproval, int pendingPlan, string planningUrl, bool needsReview,
        VacationManagementGoalResult? goal, IReadOnlyList<ActionRow> actionRows)
    {
        body.Append("<tr><td style=\"padding:8px 24px 6px\"><h3 style=\"margin:0 0 6px;color:#173b89;font-size:17px\">¿Qué otras situaciones debo revisar?</h3>");
        if (review > 0) body.Append("<span>Requiere revisión</span>");
        if (outOfDate > 0)
            body.Append("<p>Solicitud pendiente fuera de fecha. Confirma si el colaborador disfrutó las vacaciones y regulariza su estado en Buk.</p>");
        if (open > 0)
        {
            body.Append($"<p style=\"margin:0 0 6px;color:#263348;font-size:12px\"><strong>{open} {(open == 1 ? "situación abierta" : "situaciones abiertas")}</strong>: fuera de fecha {outOfDate}, requieren revisión {review}, pendientes de aprobación {pendingApproval} y planes sin solicitud {pendingPlan}.</p>");
            if (needsReview)
                body.Append("<p style=\"margin:0 0 8px;font-size:12px\"><a href=\"").Append(WebUtility.HtmlEncode(planningUrl)).Append("\" style=\"color:#173b89;font-weight:700\">Revisar situaciones en iBr EKOS</a></p>");
        }
        if (goal is not null)
        {
            var followUp = VacationAlertPresentation.PreventiveFollowUp(goal);
            if (followUp.Count > 0)
            {
                body.Append("<p style=\"margin:8px 0 5px;color:#a15c07;font-size:12px\"><strong>Próximos vencimientos</strong></p><p style=\"margin:0 0 6px;color:#52627a;font-size:12px\">Ten presentes estas vacaciones para los próximos meses. No forman parte de los días que debes planificar en este ciclo.</p><table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" style=\"border-collapse:collapse\"><tr><th align=\"left\">Colaborador</th><th align=\"right\">Días</th><th align=\"right\">Vencimiento</th></tr>");
                foreach (var row in followUp)
                    body.Append("<tr><td style=\"padding:6px;border-top:1px solid #eef1f6\">").Append(WebUtility.HtmlEncode(row.Collaborator))
                        .Append("</td><td align=\"right\" style=\"padding:6px;border-top:1px solid #eef1f6\">").Append(VacationAlertPresentation.DayCount(row.Days))
                        .Append("</td><td align=\"right\" style=\"padding:6px;border-top:1px solid #eef1f6\">").Append(row.DueDate?.ToString("dd/MM/yyyy", Culture) ?? "—").Append("</td></tr>");
                body.Append("</table>");
            }
        }
        if (open == 0 && (goal is null || VacationAlertPresentation.PreventiveFollowUp(goal).Count == 0))
            body.Append("<p style=\"margin:0;color:#536784;font-size:12px\">No hay otras situaciones que requieran atención ahora.</p>");
        body.Append("</td></tr>");
    }

    private static void AppendActionDetails(StringBuilder body, IReadOnlyList<ActionRow> actionRows)
    {
        var actionable = actionRows.Where(row => ActionBucket(row.Action) != ActionBucketKind.Other
                || row.Action.DescansoCompletado
                || row.Employee.Seccion == "Equipos bajo tu supervisión")
            .Take(MaxActionRows).ToList();
        if (actionable.Count == 0) return;

        body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" style=\"border-collapse:collapse;margin-top:6px\">");
        foreach (var row in actionable)
        {
        body.Append("<tr><td style=\"padding:7px 8px;border-top:1px solid #eef1f6;font-size:11px;color:#263348\"><strong>")
                .Append(WebUtility.HtmlEncode(row.Employee.FullName)).Append("</strong><br>")
                .Append(row.Action.Inicio.ToString("dd/MM/yyyy", Culture)).Append('–')
                .Append(row.Action.Fin.ToString("dd/MM/yyyy", Culture)).Append("<br>")
                .Append(!string.IsNullOrWhiteSpace(VacationAlertPresentation.ActionStatusLabel(row.Action))
                    ? WebUtility.HtmlEncode(VacationAlertPresentation.ActionStatusLabel(row.Action)) + " · "
                    : IsPreApproved(row.Action.Estado) ? "Preaprobada en Buk · Pendiente de aprobación · " : string.Empty)
                .Append(WebUtility.HtmlEncode(ActionInstruction(row.Employee, row.Action))).Append("</td></tr>");
        }
        body.Append("</table>");
    }

    private static void AppendHierarchyFollowUps(
        StringBuilder body,
        IReadOnlyList<VacationAlertEmployeeReport> collaborators)
    {
        var indirect = collaborators.Where(employee => employee.Seccion == "Equipos bajo tu supervisión"
                && !string.IsNullOrWhiteSpace(employee.ResponsableDirectoNombre))
            .ToList();
        if (indirect.Count == 0) return;
        body.Append("<ul style=\"margin:6px 0;padding-left:18px;font-size:11px;color:#263348\">");
        foreach (var employee in indirect)
            body.Append("<li>").Append(WebUtility.HtmlEncode(employee.FullName)).Append(": Solicita a ")
                .Append(WebUtility.HtmlEncode(employee.ResponsableDirectoNombre!))
                .Append(" que gestione este período en Buk.</li>");
        body.Append("</ul>");
    }

    private static string ActionInstruction(VacationAlertEmployeeReport employee, VacationAlertActionItem action)
    {
        if (employee.Seccion == "Equipos bajo tu supervisión")
            return action.RequiereConciliacion
                ? $"Solicita a {employee.ResponsableDirectoNombre ?? "la persona responsable"} que gestione este período en Buk; requiere revisión de fechas."
                : $"Solicita a {employee.ResponsableDirectoNombre ?? "la persona responsable"} que gestione este período en Buk.";
        if (action.RequiereConciliacion) return "Requiere revisión: revisar fechas en Buk y Conciliación de Planificación antes de aprobar.";
        if (action.PendienteFueraFecha)
            return "Solicitud pendiente fuera de fecha. Confirma si el colaborador disfrutó las vacaciones y regulariza su estado en Buk.";
        if (action.VacationIds.Count > 0 && !IsApproved(action.Estado)) return "Pendiente de aprobación en Buk.";
        if (action.PlanIds.Count > 0 && action.VacationIds.Count == 0) return "Plan sin solicitud: registra la solicitud en Buk.";
        return "Revisar la situación en iBr EKOS.";
    }

    public static string AddTestBanner(string html, string recipient)
    {
        var banner = "<div style=\"padding:10px 12px;background:#fff0f6;border-left:4px solid #ef2670;font:12px Montserrat,Arial,sans-serif\"><strong>SIMULACIÓN.</strong> Destinatario: " + WebUtility.HtmlEncode(recipient) + "</div>";
        var bodyIndex = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        var bodyTagEnd = bodyIndex < 0 ? -1 : html.IndexOf('>', bodyIndex);
        return bodyTagEnd < 0 ? banner + html : html.Insert(bodyTagEnd + 1, banner);
    }

    private static void AppendHeader(
        StringBuilder body,
        string approverName,
        DateOnly period,
        DateOnly reportDate,
        DateOnly planningDeadline,
        DateOnly registryDeadline,
        bool esPrueba,
        string? testRecipient,
        bool esRecordatorio,
        string? notaAdicional,
        DateOnly generatedAt)
    {
        body.Append("<tr><td style=\"padding:18px 24px;border-bottom:4px solid #ef2670\"><img src=\"cid:ibr-ekos-logo\" width=\"172\" alt=\"iBr EKOS\" style=\"display:block;width:172px;height:auto;border:0\"></td></tr>");
        body.Append("<tr><td style=\"padding:20px 24px 10px\"><table role=\"presentation\" class=\"header-layout\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\"><tr>");
        body.Append("<td valign=\"top\" width=\"64\" style=\"padding-right:12px\"><img src=\"cid:ibri-assistant\" width=\"56\" height=\"56\" alt=\"Ibri, asistente de iBr\" style=\"display:block;width:56px;height:56px;border:0\"></td>");
        body.Append("<td valign=\"top\"><h1 style=\"margin:0 0 6px;color:#173b89;font-size:22px;line-height:1.25;font-weight:700\">¡Hola, ");
        body.Append(WebUtility.HtmlEncode(approverName)).Append("!</h1>");
        body.Append("<p style=\"margin:0 0 6px;font-size:15px;line-height:1.5\">Soy Ibri, tu asistente de iBr. Este es el resumen ejecutivo de tu gestión vacacional.</p>");
        body.Append("<p class=\"cycle-meta\" style=\"margin:0;color:#536784;font-size:11px\">Ciclo ").Append(WebUtility.HtmlEncode(MonthLabel(period)))
            .Append(" · Fecha programada ").Append(reportDate.ToString("dd/MM/yyyy", Culture))
            .Append(" · Referencia ").Append(generatedAt.ToString("dd/MM/yyyy", Culture))
            .Append(" · Generado ").Append(generatedAt.ToString("dd/MM/yyyy", Culture))
            .Append(" · Planificación día ").Append(planningDeadline.Day.ToString(Culture))
            .Append(" · Registro Buk día ").Append(registryDeadline.Day.ToString(Culture)).Append("</p></td></tr></table></td></tr>");

        if (esPrueba)
        {
            body.Append("<tr><td style=\"padding:0 24px 10px\"><table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"background:#fff0f6;border-left:4px solid #ef2670\"><tr><td style=\"padding:9px 12px;color:#173b89;font-size:11px\"><strong>SIMULACIÓN.</strong> Enviado únicamente a ");
            body.Append(WebUtility.HtmlEncode(testRecipient ?? string.Empty));
            body.Append(". No crea alertas ni cambia estados oficiales.</td></tr></table></td></tr>");
        }

        if (esRecordatorio && !string.IsNullOrWhiteSpace(notaAdicional))
        {
            body.Append("<tr><td style=\"padding:0 24px 10px;font-size:11px;color:#536784\"><strong>Recordatorio manual.</strong> ");
            body.Append(WebUtility.HtmlEncode(notaAdicional)).Append("</td></tr>");
        }
    }

    private static void AppendExecutiveSummary(
        StringBuilder body,
        bool officialAvailable,
        decimal overdue,
        decimal dueInThreeMonths,
        decimal toPlan,
        decimal pendingApproval,
        decimal progressDone,
        decimal progressTotal,
        int progressPercent,
        decimal officialPlanned,
        decimal officialRequested,
        decimal officialTaken)
    {
        body.Append("<tr><td style=\"padding:8px 24px 4px\"><p style=\"margin:0 0 4px;color:#ef2670;font-size:10px;font-weight:700;letter-spacing:.08em;text-transform:uppercase\">Resumen ejecutivo</p>");
        body.Append("<h2 style=\"margin:0 0 10px;color:#173b89;font-size:18px;line-height:1.25\">Tu situaci&#243;n vacacional en una vista</h2>");

        body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\"><tr>");
        AppendMetricCard(body, "D&#237;as vencidos", Days(overdue), "saldos que ya superaron su vencimiento", "#FDECEE", "#B42318", first: true);
        AppendMetricCard(body, "D&#237;as por vencer &#183; 3 meses", Days(dueInThreeMonths), "vencen dentro de los pr&#243;ximos 3 meses", "#FFF7E6", "#A15C07", last: true);
        body.Append("</tr><tr>");
        AppendMetricCard(body, "D&#237;as por planificar", Days(toPlan), officialAvailable ? "pendientes del objetivo trimestral" : "saldo preventivo; no equivale a una meta trimestral", "#EEF4FF", "#173b89", first: true);
        AppendMetricCard(body, "D&#237;as pendientes de aprobaci&#243;n", Days(pendingApproval), "esperando aprobaci&#243;n en Buk", "#F3F4F6", "#374151", last: true);
        body.Append("</tr></table>");

        var progressLabel = officialAvailable ? "Avance del objetivo trimestral" : "Cobertura general del saldo en riesgo";
        var progressDetail = officialAvailable
            ? $"{Days(progressDone)} de {Days(progressTotal)} d&#237;as cubiertos en el trimestre"
            : $"{Days(progressDone)} de {Days(progressTotal)} d&#237;as del saldo preventivo cubiertos";
        body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"margin:10px 0 4px\"><tr><td>");
        body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"background:#f6f8fc;border:1px solid #dbe3f0\"><tr><td style=\"padding:10px 12px\">");
        body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\"><tr>");
        body.Append("<td class=\"progress-title\" style=\"font-size:12px;font-weight:700;color:#173b89\">").Append(progressLabel).Append("</td>");
        body.Append("<td class=\"progress-detail\" align=\"right\" style=\"font-size:12px;color:#536784\">").Append(progressPercent).Append("% &#183; ").Append(progressDetail).Append("</td></tr></table>");
        AppendProgressBar(body, progressPercent);
        body.Append("</td></tr></table></td></tr></table>");

        if (officialAvailable)
        {
            body.Append("<p style=\"margin:6px 0 0;color:#536784;font-size:11px;line-height:1.5\">En el objetivo trimestral: planificados ")
                .Append(Days(officialPlanned)).Append(" d &#183; solicitados en Buk: ").Append(Days(officialRequested))
                .Append(" d &#183; ya gozados: ").Append(Days(officialTaken)).Append(" d.</p>");
        }
        else
        {
            body.Append("<p style=\"margin:6px 0 0;color:#536784;font-size:11px;line-height:1.5\">La cobertura general y los d&#237;as por planificar corresponden a gesti&#243;n preventiva; no representan una meta trimestral oficial.</p>");
        }
        body.Append("<p style=\"margin:6px 0 0;color:#536784;font-size:11px;line-height:1.5\">El horizonte de pr&#243;ximos vencimientos es de 3 meses; los casos preventivos entre 3 y 6 meses se clasifican como nivel Alto.</p></td></tr>");
    }
    private static void AppendMetricCard(
        StringBuilder body,
        string label,
        string value,
        string hint,
        string background,
        string accent,
        bool first = false,
        bool last = false)
    {
        body.Append("<td class=\"metric-card\" width=\"50%\" valign=\"top\" style=\"padding:").Append(first ? "0 5px 8px 0" : "0 0 8px 5px").Append("\">");
        body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"background:").Append(background)
            .Append(";border-left:4px solid ").Append(accent).Append("\"><tr><td style=\"padding:10px 12px\">");
        body.Append("<span style=\"display:block;color:#536784;font-size:10px;font-weight:600;text-transform:uppercase;letter-spacing:.03em\">").Append(label).Append("</span>");
        body.Append("<strong style=\"display:block;margin:3px 0 1px;color:").Append(accent).Append(";font-size:20px;line-height:1.1\">").Append(value).Append("</strong>");
        body.Append("<span style=\"display:block;color:#536784;font-size:10px\">").Append(hint).Append("</span>");
        body.Append("</td></tr></table></td>");
    }

    private static void AppendProgressBar(StringBuilder body, int percent)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"margin-top:7px;background:#e8eef9\"><tr>");
        if (clamped > 0)
            body.Append("<td width=\"").Append(clamped).Append("%\" height=\"10\" style=\"height:10px;line-height:10px;font-size:1px;background:#173b89\">&nbsp;</td>");
        if (clamped < 100)
            body.Append("<td width=\"").Append(100 - clamped).Append("%\" height=\"10\" style=\"height:10px;line-height:10px;font-size:1px\">&nbsp;</td>");
        body.Append("</tr></table>");
    }

    private static void AppendRiskSnapshot(StringBuilder body, IReadOnlyList<VacationAlertEmployeeReport> collaborators)
    {
        var classes = new[]
        {
            VacationAlertRiskClass.Regularizacion,
            VacationAlertRiskClass.Critico,
            VacationAlertRiskClass.Alto,
            VacationAlertRiskClass.Acumulado,
            "normal"
        };

        body.Append("<tr><td style=\"padding:8px 24px 4px\"><h3 style=\"margin:0 0 8px;color:#173b89;font-size:15px\">Colaboradores por nivel de riesgo</h3>");
        body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\"><tr class=\"risk-snapshot-row\">");
        foreach (var item in classes)
        {
            var count = collaborators.Count(employee => !employee.Risk.LedgerBloqueado && employee.Risk.Clasificacion == item);
            body.Append("<td class=\"risk-card\" width=\"20%\" valign=\"top\" style=\"padding:0 4px 0 0\">");
            body.Append("<table role=\"presentation\" class=\"risk-card-inner\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\"><tr><td style=\"padding:8px 6px;background:#f6f8fc;border-top:3px solid ")
                .Append(RiskAccent(item)).Append(";text-align:center\">");
            body.Append("<strong style=\"display:block;color:#173b89;font-size:16px\">").Append(count).Append("</strong>");
            body.Append("<span style=\"display:block;color:#536784;font-size:10px\">").Append(VacationAlertRiskClass.Label(item)).Append("</span>");
            body.Append("</td></tr></table></td>");
        }
        body.Append("</tr></table></td></tr>");
    }

    private static void AppendPriorityTable(StringBuilder body, IReadOnlyList<VacationAlertEmployeeReport> priorityCases)
    {
        body.Append("<tr><td style=\"padding:10px 24px 4px\"><h3 style=\"margin:0 0 4px;color:#173b89;font-size:15px\">Casos que requieren atención</h3>");
        body.Append("<p style=\"margin:0 0 8px;color:#536784;font-size:11px\">Se muestran hasta 5 casos prioritarios entre regularizaciones, críticos y altos.</p>");

        if (priorityCases.Count == 0)
        {
            body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"background:#f6f8fc;border:1px solid #dbe3f0\"><tr><td style=\"padding:12px;color:#536784;font-size:12px\"><strong style=\"color:#173b89\">Sin casos críticos ni altos</strong><br>No hay colaboradores que requieran atención prioritaria en tu ámbito.</td></tr></table></td></tr>");
            return;
        }

        body.Append("<table role=\"presentation\" class=\"priority-table\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"border:1px solid #dbe3f0;border-collapse:collapse\">");
        body.Append("<tr class=\"priority-head\" style=\"background:#f6f8fc\">");
        body.Append("<th align=\"left\" style=\"padding:8px 10px;border-bottom:1px solid #dbe3f0;color:#536784;font-size:10px;text-transform:uppercase;letter-spacing:.03em\">Colaborador</th>");
        body.Append("<th align=\"left\" style=\"padding:8px 10px;border-bottom:1px solid #dbe3f0;color:#536784;font-size:10px;text-transform:uppercase;letter-spacing:.03em\">Nivel de riesgo</th>");
        body.Append("<th align=\"right\" style=\"padding:8px 10px;border-bottom:1px solid #dbe3f0;color:#536784;font-size:10px;text-transform:uppercase;letter-spacing:.03em\">Días por planificar</th>");
        body.Append("<th align=\"right\" style=\"padding:8px 10px;border-bottom:1px solid #dbe3f0;color:#536784;font-size:10px;text-transform:uppercase;letter-spacing:.03em\">Próximo vencimiento</th>");
        body.Append("</tr>");

        foreach (var employee in priorityCases.Take(MaxPriorityCases))
        {
            var risk = employee.Risk;
            var next = risk.Periodos.Select(item => item.VenceEl).Where(value => value.HasValue).Min();
            body.Append("<tr class=\"priority-row\">");
            body.Append("<td class=\"priority-cell\" style=\"padding:9px 10px;border-bottom:1px solid #eef1f6;color:#173b89;font-size:12px;font-weight:600\">").Append(WebUtility.HtmlEncode(employee.FullName));
            if (employee.Seccion == "Equipos bajo tu supervisión" && !string.IsNullOrWhiteSpace(employee.ResponsableDirectoNombre))
                body.Append("<br><span style=\"color:#536784;font-size:10px;font-weight:400\">Responsable directo: ").Append(WebUtility.HtmlEncode(employee.ResponsableDirectoNombre)).Append("</span>");
            body.Append("</td>");
            body.Append("<td class=\"priority-cell\" style=\"padding:9px 10px;border-bottom:1px solid #eef1f6\"><span class=\"mobile-label\" style=\"display:none\">Riesgo: </span><span style=\"display:inline-block;padding:3px 7px;background:")
                .Append(RiskBackground(risk.Clasificacion)).Append(";color:").Append(RiskAccent(risk.Clasificacion))
                .Append(";font-size:10px;font-weight:700\">").Append(VacationAlertRiskClass.Label(risk.Clasificacion)).Append("</span></td>");
            body.Append("<td class=\"priority-cell\" align=\"right\" style=\"padding:9px 10px;border-bottom:1px solid #eef1f6;color:#263348;font-size:12px;font-weight:600\"><span class=\"mobile-label\" style=\"display:none\">Días por planificar: </span>").Append(Days(risk.DiasPendientes)).Append("</td>");
            body.Append("<td class=\"priority-cell\" align=\"right\" style=\"padding:9px 10px;border-bottom:1px solid #eef1f6;color:#536784;font-size:11px\"><span class=\"mobile-label\" style=\"display:none\">Próximo vencimiento: </span>")
                .Append(next.HasValue ? next.Value.ToString("dd/MM/yyyy", Culture) : "—").Append("</td>");
            body.Append("</tr>");
        }
        body.Append("</table>");

        var remaining = priorityCases.Count - Math.Min(priorityCases.Count, MaxPriorityCases);
        if (remaining > 0)
        {
            body.Append("<p style=\"margin:8px 0 0;color:#173b89;font-size:11px;font-weight:600\">")
                .Append(remaining).Append(" caso(s) adicional(es) quedan pendientes de revisión en iBr EKOS.</p>");
        }
        body.Append("</td></tr>");
    }

    private static void AppendIncidents(
        StringBuilder body,
        int openIncidents,
        int outOfDateCount,
        int reviewCount,
        int pendingApprovalCount,
        int pendingPlanCount,
        string planningUrl,
        bool needsReview)
    {
        body.Append("<tr><td style=\"padding:10px 24px 4px\"><h3 style=\"margin:0 0 4px;color:#173b89;font-size:15px\">Incidencias y solicitudes por revisar</h3>");
        body.Append("<p style=\"margin:0 0 8px;color:#536784;font-size:11px\"><strong style=\"color:#173b89\">").Append(openIncidents)
            .Append(openIncidents == 1 ? " incidencia abierta" : " incidencias abiertas").Append("</strong></p>");
        body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\"><tr class=\"incident-count-row\">");
        AppendIncidentCounter(body, "Fuera de fecha", outOfDateCount, "#B42318", "#FDECEE");
        AppendIncidentCounter(body, "Requieren revisi&#243;n", reviewCount, "#B42318", "#FDECEE");
        AppendIncidentCounter(body, "Pendientes de aprobaci&#243;n", pendingApprovalCount, "#2455A4", "#EEF4FF");
        AppendIncidentCounter(body, "Planes sin solicitud", pendingPlanCount, "#A15C07", "#FFF7E6");
        body.Append("</tr></table>");
        if (needsReview)
        {
            body.Append("<p style=\"margin:8px 0 0;font-size:12px\"><a href=\"").Append(WebUtility.HtmlEncode(planningUrl))
                .Append("\" style=\"color:#173b89;font-weight:700;text-decoration:underline\">Revisar incidencias en iBr EKOS</a></p>");
        }
        body.Append("</td></tr>");
    }

    private static void AppendIncidentCounter(StringBuilder body, string label, int count, string accent, string background)
    {
        body.Append("<td class=\"incident-count\" width=\"25%\" valign=\"top\" style=\"padding:0 4px 0 0\"><table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"background:").Append(background)
            .Append(";border-top:2px solid ").Append(accent).Append("\"><tr><td style=\"padding:8px 6px;text-align:center\"><strong style=\"display:block;color:").Append(accent)
            .Append(";font-size:17px\">").Append(count).Append("</strong><span style=\"display:block;color:#536784;font-size:10px\">").Append(label).Append("</span></td></tr></table></td>");
    }
    private static void AppendScope(
        StringBuilder body,
        IReadOnlyList<VacationAlertEmployeeReport> personal,
        IReadOnlyList<VacationAlertEmployeeReport> direct,
        IReadOnlyList<IndirectGroup> indirectGroups)
    {
        var personalDays = personal.Sum(item => item.Risk.DiasPendientes);
        var directDays = direct.Sum(item => item.Risk.DiasPendientes);
        var indirectPeople = indirectGroups.Sum(group => group.Count);
        var indirectDays = indirectGroups.Sum(group => group.PendingDays);
        var totalPeople = personal.Count + direct.Count + indirectPeople;
        var totalDays = personalDays + directDays + indirectDays;

        body.Append("<tr><td style=\"padding:10px 24px 4px\"><h3 style=\"margin:0 0 8px;color:#173b89;font-size:15px\">Resumen de responsabilidades</h3>");
        body.Append("<table role=\"presentation\" class=\"scope-table\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"border:1px solid #dbe3f0;border-collapse:collapse;table-layout:fixed\">");
        body.Append("<tr style=\"background:#f6f8fc\"><th align=\"left\" width=\"55%\" style=\"padding:8px 10px;border-bottom:1px solid #dbe3f0;color:#536784;font-size:10px;text-transform:uppercase\">Alcance</th><th align=\"right\" width=\"20%\" style=\"padding:8px 8px;border-bottom:1px solid #dbe3f0;color:#536784;font-size:10px;text-transform:uppercase\">Personas</th><th align=\"right\" width=\"25%\" style=\"padding:8px 10px;border-bottom:1px solid #dbe3f0;color:#536784;font-size:10px;text-transform:uppercase\">D&#237;as por planificar</th></tr>");
        AppendScopeRow(body, "Situaci&#243;n personal", personal.Count, personalDays, false);
        AppendScopeRow(body, "Equipo directo", direct.Count, directDays, false);
        AppendScopeRow(body, "Supervisi&#243;n indirecta", indirectPeople, indirectDays, false);
        AppendScopeRow(body, "Total", totalPeople, totalDays, true);
        body.Append("</table></td></tr>");
    }

    private static void AppendScopeRow(StringBuilder body, string label, int people, decimal pendingDays, bool isTotal)
    {
        var weight = isTotal ? "font-weight:700;" : string.Empty;
        var fill = isTotal ? "background:#f6f8fc;" : string.Empty;
        body.Append("<tr style=\"").Append(fill).Append("\"><td style=\"padding:8px 10px;border-bottom:1px solid #eef1f6;color:#173b89;font-size:12px;").Append(weight).Append("\">").Append(label).Append("</td>");
        body.Append("<td align=\"right\" style=\"padding:8px;border-bottom:1px solid #eef1f6;color:#263348;font-size:12px;").Append(weight).Append("\">").Append(people).Append("</td>");
        body.Append("<td align=\"right\" style=\"padding:8px 10px;border-bottom:1px solid #eef1f6;color:#263348;font-size:12px;").Append(weight).Append("\">").Append(Days(pendingDays)).Append("</td></tr>");
    }
    private static void AppendCycleObjectives(
        StringBuilder body,
        bool officialAvailable,
        decimal officialNeed,
        decimal officialCoverage,
        decimal officialRequested,
        decimal officialPlanned,
        decimal toPlan,
        DateOnly planningDeadline,
        DateOnly registryDeadline)
    {
        body.Append("<tr><td style=\"padding:10px 24px 4px\"><h3 style=\"margin:0 0 8px;color:#173b89;font-size:15px\">Objetivos del ciclo</h3>");
        body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"border:1px solid #dbe3f0;border-collapse:collapse\">");

        var planningState = toPlan <= 0m ? "Cumplido" : "Pendiente";
        var registryState = officialAvailable && (officialNeed <= 0m || officialRequested >= officialNeed) ? "Cumplido" : "Pendiente";
        var planningDetail = officialAvailable
            ? $"{Days(officialCoverage)} de {VacationAlertPresentation.DayCount(officialNeed)} cubiertos"
            : $"{VacationAlertPresentation.DayCount(toPlan)} por planificar";
        var registryDetail = officialAvailable
            ? $"{Days(officialRequested)} de {VacationAlertPresentation.DayCount(officialNeed)} registrados en Buk"
            : "Se muestra cuando el ciclo oficial está disponible";

        AppendMilestoneRow(body, $"Día {planningDeadline.Day}", "Completa la planificación", planningDetail,
            officialAvailable || toPlan > 0m ? planningState : "—", planningDeadline);
        AppendMilestoneRow(body, $"Día {registryDeadline.Day}", "Completa registro y aprobaciones en Buk", registryDetail,
            officialAvailable ? registryState : "—", registryDeadline);
        body.Append("</table>");
        body.Append("<p style=\"margin:6px 0 0;color:#536784;font-size:11px\">Aprueba solo las solicitudes de tu equipo directo; tu situación personal la gestiona tu responsable y en equipos indirectos coordina con su responsable directo.</p></td></tr>");
    }

    private static void AppendMilestoneRow(
        StringBuilder body,
        string dayLabel,
        string title,
        string detail,
        string state,
        DateOnly deadline)
    {
        var completed = state == "Cumplido";
        var color = completed ? "#166534" : state == "Pendiente" ? "#A15C07" : "#536784";
        var fill = completed ? "#EDF8F1" : state == "Pendiente" ? "#FFF7E6" : "#F3F4F6";
        body.Append("<tr><td style=\"padding:8px 10px;border-bottom:1px solid #eef1f6;vertical-align:top\" width=\"32%\"><strong style=\"color:#173b89;font-size:12px\">")
            .Append(dayLabel).Append("</strong> <span style=\"color:#536784;font-size:10px\">· ").Append(deadline.ToString("dd/MM/yyyy", Culture)).Append("</span></td>");
        body.Append("<td style=\"padding:8px 10px;border-bottom:1px solid #eef1f6;font-size:11px\"><strong style=\"color:#263348\">").Append(title).Append("</strong><br><span style=\"color:#536784\">")
            .Append(detail).Append("</span></td>");
        body.Append("<td align=\"right\" style=\"padding:8px 10px;border-bottom:1px solid #eef1f6;font-size:10px\"><span style=\"display:inline-block;padding:3px 7px;background:")
            .Append(fill).Append(";color:").Append(color).Append(";font-weight:700\">").Append(state).Append("</span></td></tr>");
    }

    private static void AppendCallsToAction(
        StringBuilder body,
        string dashboardUrl,
        string planningUrl,
        bool needsPlanning)
    {
        body.Append("<tr><td style=\"padding:14px 24px 12px\"><table role=\"presentation\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\"><tr><td bgcolor=\"#173b89\" style=\"padding:12px 20px\"><a href=\"")
            .Append(WebUtility.HtmlEncode(planningUrl))
            .Append("\" style=\"color:#ffffff;font-size:14px;font-weight:700;text-decoration:none;font-family:Montserrat,Arial,sans-serif\">Ir a planificación vacacional</a></td></tr></table>");
        body.Append("<p style=\"margin:9px 0 0;color:#536784;font-size:12px\"><a href=\"")
            .Append(WebUtility.HtmlEncode(dashboardUrl)).Append("\" style=\"color:#173b89;font-weight:600;text-decoration:underline\">Ver detalle en iBr EKOS</a>");
        if (needsPlanning) body.Append(" · Revisa primero los días requeridos que aparecen arriba.");
        body.Append("</p>");
        body.Append("</td></tr>");
    }
    private static void AppendFooter(StringBuilder body, IReadOnlyList<VacationAlertBlockedReport> blocked)
    {
        body.Append("<tr><td style=\"padding:6px 24px 12px\">");
        if (blocked.Count > 0)
        {
            body.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"background:#fff0f6;border-left:4px solid #ef2670\"><tr><td style=\"padding:9px 12px;color:#7a3151;font-size:11px\"><strong>Vacaciones por confirmar.</strong> ")
                .Append(blocked.Count).Append(" colaborador(es) tienen un saldo por validar antes de considerar definitivo el avance.</td></tr></table>");
        }
        body.Append("</td></tr>");
        body.Append("<tr><td style=\"padding:12px 24px;background:#f6f8fc;font-size:12px;color:#536784;line-height:1.6\">El PDF adjunto contiene el detalle completo de la gestión y de cada colaborador.<br><br>Un abrazo,<br><strong style=\"color:#173b89\">Ibri · iBr EKOS</strong></td></tr>");
    }

    private static bool IsPriorityClass(string? classification) => classification is
        VacationAlertRiskClass.Regularizacion or VacationAlertRiskClass.Critico or VacationAlertRiskClass.Alto;

    private static decimal PendingApprovalDays(IReadOnlyList<VacationAlertEmployeeReport> collaborators) =>
        collaborators.Sum(item => Math.Max(0m, item.Risk.DiasRegistradosBuk - item.Risk.DiasAprobadosBuk));

    private static string RiskAccent(string? classification) => classification switch
    {
        VacationAlertRiskClass.Regularizacion => "#9F1239",
        VacationAlertRiskClass.Critico => "#B42318",
        VacationAlertRiskClass.Alto => "#A15C07",
        VacationAlertRiskClass.Acumulado => "#1D4ED8",
        _ => "#166534"
    };

    private static string RiskBackground(string? classification) => classification switch
    {
        VacationAlertRiskClass.Regularizacion => "#FDECEE",
        VacationAlertRiskClass.Critico => "#FEF2F2",
        VacationAlertRiskClass.Alto => "#FFF7E6",
        VacationAlertRiskClass.Acumulado => "#EEF4FF",
        _ => "#EDF8F1"
    };

    private static ActionBucketKind ActionBucket(VacationAlertActionItem action)
    {
        if (action.RequiereConciliacion) return ActionBucketKind.Review;
        if (action.PendienteFueraFecha) return ActionBucketKind.OutOfDate;
        if (action.VacationIds.Count > 0 && !IsApproved(action.Estado)) return ActionBucketKind.PendingApproval;
        if (action.VacationIds.Count == 0 && action.PlanIds.Count > 0) return ActionBucketKind.PendingPlan;
        return ActionBucketKind.Other;
    }

    private static bool IsApproved(string? status) =>
        string.Equals(status, "approved", StringComparison.OrdinalIgnoreCase);

    private static bool IsPreApproved(string? status) =>
        string.Equals(status, "pre_approved", StringComparison.OrdinalIgnoreCase)
        || string.Equals(status, "preapproved", StringComparison.OrdinalIgnoreCase);

    private static string ResolveBaseUrl(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.IsLoopback
            || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            baseUrl = "https://ibr.pe";

        return baseUrl.TrimEnd('/');
    }

    private static string MonthLabel(DateOnly period)
    {
        var month = period.ToString("MMMM yyyy", Culture);
        return string.IsNullOrWhiteSpace(month) ? period.ToString("MM/yyyy", Culture) : char.ToUpper(month[0], Culture) + month[1..];
    }

    private static string Days(decimal value) => value.ToString("0.##", Culture);

    private sealed record ActionRow(VacationAlertEmployeeReport Employee, VacationAlertActionItem Action);

    private sealed record IndirectGroup(string Responsable, int Count, decimal PendingDays, int PriorityCount);

    private enum ActionBucketKind
    {
        OutOfDate,
        Review,
        PendingApproval,
        PendingPlan,
        Other
    }
}
