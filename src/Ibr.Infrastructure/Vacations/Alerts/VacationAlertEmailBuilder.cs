using System.Globalization;
using System.Net;
using System.Text;
using Ibr.Application.Vacations.Alerts;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>
/// Plantilla única del informe inicial de alertas. La usan tanto la generación oficial como el
/// simulador de Remuneraciones; el simulador solo cambia el asunto (PRUEBA) y el destinatario.
/// </summary>
internal static class VacationAlertEmailBuilder
{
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
        string? notaAdicional = null)
    {
        var subject = BuildSubject(period, esPrueba, esRecordatorio);
        var body = new StringBuilder();

        body.Append("<!doctype html><html><body style=\"font-family:Segoe UI,Arial,sans-serif;color:#1e293b\">");
        body.Append("<div style=\"max-width:1080px;margin:0 auto;padding:20px\">");

        if (esPrueba)
        {
            body.Append("<div style=\"margin:0 0 16px;padding:12px;background:#fff7ed;border:1px solid #fdba74;border-radius:8px\">");
            body.Append("<strong>CORREO DE PRUEBA.</strong> No es una alerta oficial y no se registró en el outbox. ");
            body.Append("Destinatario de prueba: ");
            body.Append(WebUtility.HtmlEncode(testRecipient ?? string.Empty));
            body.Append("</div>");
        }

        if (esRecordatorio)
        {
            body.Append("<div style=\"margin:0 0 16px;padding:12px;background:#eff6ff;border:1px solid #bfdbfe;border-radius:8px\">");
            body.Append("<strong>Recordatorio manual.</strong> La necesidad original no cambió; ");
            body.Append("revisa el avance y completa la planificación/registro antes de los plazos indicados.");
            body.Append("</div>");
        }

        body.Append("<h2 style=\"margin:0 0 8px\">");
        body.Append(esRecordatorio ? "Recordatorio de riesgo vacacional - " : "Informe de riesgo vacacional - ");
        body.Append(WebUtility.HtmlEncode(MonthLabel(period)));
        body.Append("</h2><p style=\"margin:0 0 16px\">Hola ");
        body.Append(WebUtility.HtmlEncode(approverName));
        body.Append(esRecordatorio
            ? ", este es un recordatorio de los colaboradores de tu equipo con riesgo crítico, alto o regularización pendiente.</p>"
            : ", este informe identifica a los colaboradores de tu equipo con riesgo crítico, alto o regularización pendiente.</p>");

        if (!string.IsNullOrWhiteSpace(notaAdicional))
        {
            body.Append("<p style=\"margin:0 0 16px;padding:10px 12px;background:#f1f5f9;border-left:4px solid #64748b;border-radius:4px;font-size:12px\">");
            body.Append(WebUtility.HtmlEncode(notaAdicional));
            body.Append("</p>");
        }

        body.Append("<p style=\"margin:0 0 16px;padding:12px;background:#f8fafc;border:1px solid #e2e8f0;border-radius:8px\">");
        body.Append("<strong>Fecha del informe:</strong> ");
        body.Append(WebUtility.HtmlEncode(reportDate.ToString("dd/MM/yyyy", Culture)));
        body.Append(" &nbsp;|&nbsp; <strong>Límite de planificación:</strong> ");
        body.Append(WebUtility.HtmlEncode(planningDeadline.ToString("dd/MM/yyyy", Culture)));
        body.Append(" &nbsp;|&nbsp; <strong>Límite de registro en Buk:</strong> ");
        body.Append(WebUtility.HtmlEncode(registryDeadline.ToString("dd/MM/yyyy", Culture)));
        body.Append("<br><strong>Días de riesgo:</strong> ");
        body.Append(Days(riskTotal));
        body.Append(" &nbsp;|&nbsp; <strong>Planificado:</strong> ");
        body.Append(Days(plannedTotal));
        body.Append(" &nbsp;|&nbsp; <strong>Registrado en Buk:</strong> ");
        body.Append(Days(registeredTotal));
        body.Append(" &nbsp;|&nbsp; <strong>Aprobado:</strong> ");
        body.Append(Days(approvedTotal));
        body.Append(" &nbsp;|&nbsp; <strong>Cobertura única:</strong> ");
        body.Append(Days(coverageTotal));
        body.Append("</p>");

        if (blocked.Count > 0)
        {
            body.Append("<div style=\"margin:0 0 16px;padding:12px;background:#fef2f2;border:1px solid #fecaca;border-radius:8px\">");
            body.Append("<strong>Informe no definitivo:</strong> el ledger de los siguientes colaboradores requiere revisión. ");
            body.Append("Sus días no se presentan como definitivos hasta regularizar el saldo oficial.");
            body.Append("<ul style=\"margin:8px 0 0 18px;padding:0\">");
            foreach (var item in blocked)
            {
                body.Append("<li>");
                body.Append(WebUtility.HtmlEncode(item.FullName));
                body.Append(" — ");
                body.Append(WebUtility.HtmlEncode(item.Motivo));
                body.Append("</li>");
            }
            body.Append("</ul></div>");
        }

        body.Append("<table style=\"width:100%;border-collapse:collapse;font-size:12px\">");
        body.Append("<thead><tr style=\"background:#eef2ff;text-align:left\">");
        AppendHeader(body, "Colaborador");
        AppendHeader(body, "Clasificación");
        AppendHeader(body, "Riesgo");
        AppendHeader(body, "Vencido");
        AppendHeader(body, "Acumulado");
        AppendHeader(body, "Crítico");
        AppendHeader(body, "Alto");
        AppendHeader(body, "Planificado");
        AppendHeader(body, "Registrado Buk");
        AppendHeader(body, "Aprobado");
        AppendHeader(body, "Pendiente");
        AppendHeader(body, "Política");
        body.Append("</tr></thead><tbody>");

        foreach (var employee in collaborators)
        {
            var risk = employee.Risk;
            body.Append("<tr>");
            AppendCell(body, EmployeeCell(employee));
            AppendCell(body, WebUtility.HtmlEncode(VacationAlertRiskClass.Label(risk.Clasificacion)));
            AppendCellRight(body, Days(risk.DiasRiesgo));
            AppendCellRight(body, Days(risk.DiasVencidos));
            AppendCellRight(body, Days(risk.DiasAcumulados));
            AppendCellRight(body, Days(risk.DiasCriticos));
            AppendCellRight(body, Days(risk.DiasAltos));
            AppendCellRight(body, Days(risk.DiasPlanificadosValidos));
            AppendCellRight(body, Days(risk.DiasRegistradosBuk));
            AppendCellRight(body, Days(risk.DiasAprobadosBuk));
            AppendCellRight(body, Days(risk.DiasPendientes));
            AppendCell(body, WebUtility.HtmlEncode(risk.PoliticaVencidos));
            body.Append("</tr>");

            body.Append("<tr><td colspan=\"12\" style=\"padding:0 8px 10px;border-bottom:1px solid #f1f5f9;color:#475569\">");
            body.Append("<div style=\"font-size:11px;margin-top:4px\"><strong>Periodos:</strong> ");
            if (risk.Periodos.Count == 0)
            {
                body.Append("sin detalle de periodos.");
            }
            else
            {
                body.Append(string.Join(" &nbsp;|&nbsp; ", risk.Periodos.Select(PeriodText)));
            }
            body.Append("</div></td></tr>");
        }

        body.Append("</tbody></table>");
        body.Append("<p style=\"margin:18px 0 0;font-size:12px;color:#64748b\">");
        body.Append("Este correo fue generado automáticamente por IBR Management. Ingresa al portal de Control de Vacaciones para revisar y planificar.");
        body.Append("</p></div></body></html>");
        return (subject, body.ToString());
    }

    /// <summary>
    /// Agrega el aviso de correo de prueba a un HTML ya generado (por ejemplo, una notificación
    /// histórica) sin alterar su contenido original.
    /// </summary>
    public static string AddTestBanner(string html, string recipient)
    {
        var banner = "<div style=\"margin:0 0 16px;padding:12px;background:#fff7ed;border:1px solid #fdba74;border-radius:8px;font-family:Segoe UI,Arial,sans-serif\">" +
                     "<strong>CORREO DE PRUEBA.</strong> No es una notificación oficial. Destinatario de prueba: " +
                     WebUtility.HtmlEncode(recipient) +
                     "</div>";

        var bodyIndex = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        if (bodyIndex < 0)
            return banner + html;

        var bodyTagEnd = html.IndexOf('>', bodyIndex);
        if (bodyTagEnd < 0)
            return banner + html;

        return html.Insert(bodyTagEnd + 1, banner);
    }

    private static string BuildSubject(DateOnly period, bool esPrueba, bool esRecordatorio)
    {
        var prefix = esPrueba ? "[PRUEBA] " : string.Empty;
        var kind = esRecordatorio ? "Recordatorio de planificación y registro" : "Informe de riesgo crítico y alto";
        return $"{prefix}[Vacaciones] {kind} - {MonthLabel(period)}";
    }

    private static string MonthLabel(DateOnly period)
    {
        var month = period.ToString("MMMM yyyy", Culture);
        return string.IsNullOrWhiteSpace(month)
            ? period.ToString("MM/yyyy", Culture)
            : char.ToUpper(month[0], Culture) + month[1..];
    }

    private static string EmployeeCell(VacationAlertEmployeeReport employee)
    {
        var boss = string.IsNullOrWhiteSpace(employee.BossName)
            ? string.Empty
            : $"<span style=\"color:#64748b\">Jefe: {WebUtility.HtmlEncode(employee.BossName)}</span><br>";
        return $"<strong>{WebUtility.HtmlEncode(employee.FullName)}</strong><br>{boss}<span style=\"color:#64748b\">{WebUtility.HtmlEncode(employee.Email)}</span>";
    }

    private static string PeriodText(VacationAlertRiskPeriod period)
    {
        var expiration = period.VenceEl is { } date
            ? $"vence {date.ToString("dd/MM/yyyy", Culture)}"
            : "sin vencimiento";
        return $"{WebUtility.HtmlEncode(period.Periodo)} · {WebUtility.HtmlEncode(period.Bolsa)} · {Days(period.Dias)} d · {WebUtility.HtmlEncode(period.ClasificacionLabel)} · {WebUtility.HtmlEncode(expiration)}";
    }

    private static void AppendHeader(StringBuilder body, string text) =>
        body.Append("<th style=\"padding:8px;border-bottom:1px solid #cbd5e1;white-space:nowrap\">")
            .Append(WebUtility.HtmlEncode(text))
            .Append("</th>");

    private static void AppendCell(StringBuilder body, string html) =>
        body.Append("<td style=\"padding:8px;border-bottom:1px solid #f1f5f9;vertical-align:top\">")
            .Append(html)
            .Append("</td>");

    private static void AppendCellRight(StringBuilder body, string text) =>
        body.Append("<td style=\"padding:8px;border-bottom:1px solid #f1f5f9;text-align:right;white-space:nowrap\">")
            .Append(text)
            .Append("</td>");

    private static string Days(decimal value) => value.ToString("0.##", Culture);
}
