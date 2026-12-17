using System.Globalization;
using Ibr.Application.Vacations.Alerts;
using Ibr.Application.Vacations.ManagementGoals;
using SkiaSharp;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>Genera el PDF corporativo desde el mismo informe usado por el correo y el simulador.</summary>
internal static class VacationAlertPdfBuilder
{
    private const float PageWidth = 595f;
    private const float PageHeight = 842f;
    private const float Margin = 34f;
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("es-PE");
    private static readonly SKColor Navy = new(21, 55, 133);
    private static readonly SKColor Pink = new(241, 36, 111);
    private static readonly SKColor Ink = new(31, 41, 55);
    private static readonly SKColor Muted = new(100, 116, 139);
    private static readonly SKColor PaleBlue = new(239, 244, 255);
    private static readonly SKColor PalePink = new(255, 240, 246);
    private static readonly SKColor Rule = new(222, 228, 237);

    public static byte[] Build(VacationAlertApproverReport report, DateOnly generatedAt, byte[] logoBytes, byte[] assistantBytes)
    {
        using var stream = new MemoryStream();
        using var document = SKDocument.CreatePdf(stream);
        using var regular = LoadTypeface("Montserrat-Regular.ttf");
        using var semibold = LoadTypeface("Montserrat-SemiBold.ttf");
        using var bold = LoadTypeface("Montserrat-Bold.ttf");
        using var logo = SKBitmap.Decode(logoBytes);
        using var assistant = SKBitmap.Decode(assistantBytes);

        var employeePages = PaginateEmployees(
            report, report.FechaLimitePlanificacion, report.FechaLimiteRegistroBuk, regular, semibold, bold);
        if (employeePages.Count == 0) employeePages.Add([]);
        var blockedPages = report.Bloqueados.Chunk(14).ToList();
        IReadOnlyList<VacationAlertPlanningRow> planningRows = report.ObjetivoGestion is null
            ? []
            : VacationAlertPresentation.RequiredPlanning(report.ObjetivoGestion);
        const int firstPagePlanningRows = 4;
        var planningContinuationPages = planningRows.Count <= firstPagePlanningRows
            ? []
            : planningRows.Skip(firstPagePlanningRows).Chunk(18).ToList();
        var followUpRows = report.ObjetivoGestion is null
            ? []
            : VacationAlertPresentation.PreventiveFollowUp(report.ObjetivoGestion);
        const int firstPageFollowUpRows = 12;
        var followUpContinuationPages = followUpRows.Count <= firstPageFollowUpRows
            ? []
            : followUpRows.Skip(firstPageFollowUpRows).Chunk(18).ToList();
        var coverageRows = BuildCoverageRows(report);
        const int firstPageCoverageRows = 4;
        var coveragePages = coverageRows.Skip(firstPageCoverageRows).Chunk(22).ToList();
        var totalPages = 1 + planningContinuationPages.Count + employeePages.Count + blockedPages.Count
            + followUpContinuationPages.Count + coveragePages.Count + 2;
        var page = 1;

        var executive = document.BeginPage(PageWidth, PageHeight);
        DrawHeader(executive, report, generatedAt, logo, assistant, regular, semibold, bold);
        DrawExecutivePage(executive, report, planningRows.Take(firstPagePlanningRows).ToList(), regular, semibold, bold);
        DrawFooter(executive, page++, totalPages, regular);
        document.EndPage();

        foreach (var rows in coveragePages)
        {
            var canvas = document.BeginPage(PageWidth, PageHeight);
            DrawHeader(canvas, report, generatedAt, logo, assistant, regular, semibold, bold);
            DrawManagementCoverage(canvas, report.ObjetivoGestion!, rows, regular, semibold, bold);
            DrawFooter(canvas, page++, totalPages, regular);
            document.EndPage();
        }

        foreach (var rows in planningContinuationPages)
        {
            var canvas = document.BeginPage(PageWidth, PageHeight);
            DrawHeader(canvas, report, generatedAt, logo, assistant, regular, semibold, bold);
            DrawPlanningContinuation(canvas, rows, regular, semibold, bold);
            DrawFooter(canvas, page++, totalPages, regular);
            document.EndPage();
        }

        foreach (var rows in employeePages)
        {
            var canvas = document.BeginPage(PageWidth, PageHeight);
            DrawHeader(canvas, report, generatedAt, logo, assistant, regular, semibold, bold);
            DrawEmployeeCards(canvas, rows, 158f, report.FechaLimitePlanificacion,
                report.FechaLimiteRegistroBuk, regular, semibold, bold,
                showEmptyState: report.Colaboradores.Count == 0);
            DrawFooter(canvas, page++, totalPages, regular);
            document.EndPage();
        }

        foreach (var rows in blockedPages)
        {
            var canvas = document.BeginPage(PageWidth, PageHeight);
            DrawHeader(canvas, report, generatedAt, logo, assistant, regular, semibold, bold);
            DrawBlockedDetails(canvas, rows, 158f, regular, bold);
            DrawFooter(canvas, page++, totalPages, regular);
            document.EndPage();
        }

        var situations = document.BeginPage(PageWidth, PageHeight);
        DrawHeader(situations, report, generatedAt, logo, assistant, regular, semibold, bold);
        DrawOtherSituations(situations, report, followUpRows.Take(firstPageFollowUpRows).ToList(), 164f, regular, semibold, bold);
        DrawFooter(situations, page++, totalPages, regular);
        document.EndPage();

        foreach (var rows in followUpContinuationPages)
        {
            var continuation = document.BeginPage(PageWidth, PageHeight);
            DrawHeader(continuation, report, generatedAt, logo, assistant, regular, semibold, bold);
            DrawFollowUpContinuation(continuation, rows, 164f, regular, semibold, bold);
            DrawFooter(continuation, page++, totalPages, regular);
            document.EndPage();
        }

        var indicators = document.BeginPage(PageWidth, PageHeight);
        DrawHeader(indicators, report, generatedAt, logo, assistant, regular, semibold, bold);
        DrawQuarterlyAndMethodology(indicators, report, 164f, regular, bold);
        DrawFooter(indicators, page, totalPages, regular);
        document.EndPage();
        document.Close();
        return stream.ToArray();
    }

    private static void DrawHeader(SKCanvas canvas, VacationAlertApproverReport report, DateOnly generatedAt,
        SKBitmap logo, SKBitmap assistant, SKTypeface regular, SKTypeface semibold, SKTypeface bold)
    {
        canvas.Clear(SKColors.White);
        var logoRect = new SKRect(Margin, 24, Margin + 172, 79);
        canvas.DrawBitmap(logo, logoRect, SKSamplingOptions.Default, new SKPaint { IsAntialias = true });
        var assistantRect = new SKRect(PageWidth - Margin - 38, 27, PageWidth - Margin, 65);
        canvas.DrawBitmap(assistant, assistantRect, SKSamplingOptions.Default, new SKPaint { IsAntialias = true });
        DrawText(canvas, "GESTIÓN VACACIONAL", PageWidth - Margin, 84, 8.5f, semibold, Pink, SKTextAlign.Right);
        DrawText(canvas, $"Informe del ciclo · {Month(report.Periodo)}", Margin, 111, 20, bold, Navy);
        DrawText(canvas, $"Responsable: {report.AprobadorNombre}   Programado: {report.FechaInforme:dd/MM/yyyy}",
            Margin, 130, 9.2f, regular, Muted);
        DrawText(canvas, $"Referencia: {generatedAt:dd/MM/yyyy}   Generado: {generatedAt:dd/MM/yyyy}",
            Margin, 143, 9.2f, regular, Muted);
        canvas.DrawLine(Margin, 151, PageWidth - Margin, 151, new SKPaint { Color = Rule, StrokeWidth = 1 });
    }

    private static float DrawSummary(SKCanvas canvas, VacationAlertApproverReport report, SKTypeface regular, SKTypeface bold)
    {
        var matrixTop = 166f;
        if (report.NecesidadTrimestralDisponible)
        {
            DrawText(canvas, "Necesidad de vacaciones del trimestre", Margin, 166, 10, bold, Navy);
            var values = new[]
            {
                ("Días necesarios", Days(report.NecesidadTrimestral), PaleBlue),
                ("Vencidos", Days(report.VencidoTrimestral), PalePink),
                ("Por vencer", Days(report.PorVencerTrimestral), PaleBlue),
                ("Ya planificados", Days(report.DiasPlanificadosTrimestral), PalePink)
            };
            var gap = 8f;
            var width = (PageWidth - 2 * Margin - 3 * gap) / 4;
            for (var index = 0; index < values.Length; index++)
            {
                var x = Margin + index * (width + gap);
                DrawCard(canvas, new SKRect(x, 179, x + width, 226), values[index].Item3);
                DrawText(canvas, values[index].Item1, x + 8, 196, 8, regular, Muted);
                DrawText(canvas, values[index].Item2, x + 8, 216, 15, bold, Navy);
            }
            DrawText(canvas,
                $"Solicitados en Buk: {Days(report.DiasSolicitadosBukTrimestral)} d   ·   Ya gozados: {Days(report.CumplimientoOficialTrimestral)} d   ·   Por planificar: {Days(report.PendientePlanificacionTrimestral)} d",
                Margin, 246, 8.2f, regular, Ink);
            matrixTop = 280f;
        }
        if (report.ObjetivoGestion is { } goal)
        {
            var goalTop = matrixTop + 12f;
            DrawText(canvas, "Objetivo de gestión vacacional", Margin, goalTop, 10, bold, Navy);
            var overdue = goal.PriorityNeeds.Where(item => item.Status == VacationManagementPriorityStatus.Overdue).Sum(item => item.PendingDays);
            var critical = goal.PriorityNeeds.Where(item => item.Status == VacationManagementPriorityStatus.InPlanningHorizon).Sum(item => item.PendingDays);
            var preventive = goal.PriorityNeeds.Where(item => item.Status == VacationManagementPriorityStatus.Preventive).Sum(item => item.PendingDays);
            var followUp = goal.FollowUpNeeds.Sum(item => item.PendingDays);
            DrawText(canvas, $"PLANIFICACIÓN REQUERIDA: {VacationAlertPresentation.DayCount(goal.PendingPlanningDays)}",
                Margin, goalTop + 16f, 14f, bold, Navy);
            DrawText(canvas, $"Ciclo: {Month(goal.PlanningStart)}–{Month(goal.PlanningEnd)}   ·   Cobertura ya gestionada: {Days(goal.TotalEligibleCoverageDays)} d",
                Margin, goalTop + 31f, 8.1f, regular, Ink);
            var priorityText = $"Desglose del motor: vencidos {Days(overdue)} d · críticos {Days(critical)} d · prevención obligatoria {Days(preventive)} d · seguimiento futuro {Days(followUp)} d.";
            var priorityLines = WrapLines(priorityText, PageWidth - 2 * Margin, 8f, regular);
            var linesTop = goalTop + 44f;
            for (var index = 0; index < priorityLines.Count; index++)
                DrawText(canvas, priorityLines[index], Margin, linesTop + index * 11, 8f, regular, Ink);
            var additionalLine = goal.AdditionalNonPriorityDays > 0m
                ? $"El motor asigna {VacationAlertPresentation.DayCount(goal.AdditionalNonPriorityDays)} adicionales a otros colaboradores para completar la necesidad total."
                : $"Meta teórica de consumo: {Days(goal.ConsumptionTargetDays)} d; es una referencia gerencial y no una obligación adicional.";
            var additionalLines = WrapLines(additionalLine, PageWidth - 2 * Margin, 8f, regular);
            for (var index = 0; index < additionalLines.Count; index++)
                DrawText(canvas, additionalLines[index], Margin, linesTop + (priorityLines.Count + index) * 11, 8f, regular, Navy);
            var namedAdditional = goal.AdditionalRecommendations
                .Select(item => $"{item.EmployeeName ?? $"Colaborador {item.EmployeeId}"}: {Days(item.Days)} d")
                .ToList();
            var namedLines = WrapLines(namedAdditional.Count == 0 ? string.Empty : $"Opciones adicionales: {string.Join(" · ", namedAdditional)}",
                PageWidth - 2 * Margin, 8f, regular);
            for (var index = 0; index < namedLines.Count; index++)
                DrawText(canvas, namedLines[index], Margin, linesTop + (priorityLines.Count + additionalLines.Count + index) * 11, 8f, regular, Navy);
            var overlapNote = HasRecommendationFollowUpOverlap(goal)
                ? "Las personas sugeridas que también aparecen en seguimiento preventivo corresponden a los mismos saldos; no son días adicionales."
                : string.Empty;
            var overlapLines = WrapLines(overlapNote, PageWidth - 2 * Margin, 7.5f, regular);
            for (var index = 0; index < overlapLines.Count; index++)
                DrawText(canvas, overlapLines[index], Margin,
                    linesTop + (priorityLines.Count + additionalLines.Count + namedLines.Count + index) * 11,
                    7.5f, regular, Muted);
            matrixTop = linesTop + (priorityLines.Count + additionalLines.Count + namedLines.Count + overlapLines.Count) * 11 + 5;
        }
        return matrixTop;
    }

    private static void DrawExecutivePage(SKCanvas canvas, VacationAlertApproverReport report,
        IReadOnlyList<VacationAlertPlanningRow> rows, SKTypeface regular, SKTypeface semibold, SKTypeface bold)
    {
        var goal = report.ObjetivoGestion;
        DrawText(canvas, "¿Cuántos días debo planificar?", Margin, 166, 14, bold, Navy);
        if (goal is null)
        {
            DrawSurfaceCard(canvas, new SKRect(Margin, 176, PageWidth - Margin, 224), PalePink, Rule);
            DrawText(canvas, "El objetivo del ciclo no está disponible para este alcance.", Margin + 12, 201, 9.5f, semibold, Ink);
        }
        else
        {
            DrawSurfaceCard(canvas, new SKRect(Margin, 178, PageWidth - Margin, 237), PaleBlue, Rule);
            DrawText(canvas, VacationAlertPresentation.DayCount(goal.PendingPlanningDays), Margin + 14, 215, 27, bold, Navy);
            var categoryText = string.Join("   ·   ", VacationAlertPresentation.RequiredCategories(goal)
                .Select(category => $"{category.Label} {Days(category.Days)} d"));
            DrawText(canvas, categoryText,
                PageWidth - Margin - 12, 211, 9.2f, semibold, Ink, SKTextAlign.Right);
            DrawText(canvas, $"Ciclo: {Month(goal.PlanningStart)} a {Month(goal.PlanningEnd)}",
                PageWidth - Margin - 12, 228, 8.2f, regular, Muted, SKTextAlign.Right);
        }

        DrawText(canvas, "¿A quién debo planificar?", Margin, 263, 14, bold, Navy);
        var xName = Margin + 8;
        var xPriority = 322f;
        var xDays = 436f;
        var xDue = PageWidth - Margin - 8;
        DrawSurfaceCard(canvas, new SKRect(Margin, 271, PageWidth - Margin, 292), PaleBlue, Rule);
        DrawText(canvas, "COLABORADOR", xName, 285, 7.3f, semibold, Muted);
        DrawText(canvas, "PRIORIDAD", xPriority, 285, 7.3f, semibold, Muted);
        DrawText(canvas, "DÍAS", xDays, 285, 7.3f, semibold, Muted, SKTextAlign.Right);
        DrawText(canvas, "VENCE", xDue, 285, 7.3f, semibold, Muted, SKTextAlign.Right);
        var y = 292f;
        foreach (var row in rows)
        {
            var nameLines = WrapLines(row.Collaborator, xPriority - xName - 10, 8.3f, regular);
            var rowHeight = Math.Max(25f, nameLines.Count * 10f + 12f);
            DrawSurfaceCard(canvas, new SKRect(Margin, y, PageWidth - Margin, y + rowHeight), SKColors.White, Rule);
            for (var index = 0; index < nameLines.Count; index++)
                DrawText(canvas, nameLines[index], xName, y + 12 + index * 10, 8.3f, regular, Ink);
            DrawText(canvas, row.Priority, xPriority, y + 16, 8f, regular, Muted);
            DrawText(canvas, Days(row.Days), xDays, y + 16, 8.3f, semibold, Navy, SKTextAlign.Right);
            DrawText(canvas, row.DueDate?.ToString("dd/MM/yyyy", Culture) ?? "—", xDue, y + 16, 8f, regular, Ink, SKTextAlign.Right);
            y += rowHeight + 1;
        }
        if (goal is not null)
        {
            DrawText(canvas, $"Total requerido en el ciclo: {VacationAlertPresentation.DayCount(goal.PendingPlanningDays)}",
                PageWidth - Margin - 8, y + 14, 9.2f, bold, Navy, SKTextAlign.Right);
            y += 22;
        }
        else y += 6;

        var milestonesY = Math.Max(y + 7, 464f);
        DrawText(canvas, "¿Hasta cuándo tengo plazo?", Margin, milestonesY, 14, bold, Navy);
        DrawMilestoneCard(canvas, $"Día {report.FechaLimitePlanificacion.Day}", "Completa la planificación requerida",
            report.FechaLimitePlanificacion, Margin, milestonesY + 9, regular, semibold, bold);
        DrawMilestoneCard(canvas, $"Día {report.FechaLimiteRegistroBuk.Day}", "Completa el registro y las aprobaciones en Buk",
            report.FechaLimiteRegistroBuk, PageWidth / 2 + 4, milestonesY + 9, regular, semibold, bold);

        var policyY = milestonesY + 91;
        DrawText(canvas, "¿Puedo planificar después del vencimiento?", Margin, policyY, 14, bold, Navy);
        DrawSurfaceCard(canvas, new SKRect(Margin, policyY + 8, PageWidth - Margin, Math.Min(policyY + 82, PageHeight - 52)),
            report.PeriodoAdaptacionActivo ? PalePink : PaleBlue, Rule);
        var message = report.PeriodoAdaptacionActivo
            ? $"Hasta el {report.FechaFinAdaptacion:dd/MM/yyyy}, durante la adaptación a iBr EKOS, puedes programar excepcionalmente vacaciones después de su vencimiento para facilitar su regularización. Se conserva la fecha original y la condición de vencidas; esta flexibilidad no amplía los plazos legales."
            : "Programa las vacaciones por vencer antes de su fecha de vencimiento.";
        var lines = WrapLines(message, PageWidth - 2 * Margin - 24, 8.5f, regular);
        for (var index = 0; index < lines.Count && policyY + 29 + index * 11 < PageHeight - 48; index++)
            DrawText(canvas, lines[index], Margin + 12, policyY + 27 + index * 11, 8.5f, regular, Ink);
        if (goal is not null)
            DrawManagementCoverageInline(canvas, goal, BuildCoverageRows(report).Take(4).ToList(),
                policyY + 90, regular, semibold, bold);
    }

    private static void DrawMilestoneCard(SKCanvas canvas, string title, string description, DateOnly date,
        float x, float top, SKTypeface regular, SKTypeface semibold, SKTypeface bold)
    {
        var width = PageWidth / 2 - Margin - 4;
        DrawSurfaceCard(canvas, new SKRect(x, top, x + width, top + 67), PaleBlue, Rule);
        DrawText(canvas, title, x + 9, top + 18, 10, bold, Navy);
        var lines = WrapLines(description, width - 18, 7.6f, regular);
        for (var index = 0; index < lines.Count && index < 2; index++)
            DrawText(canvas, lines[index], x + 9, top + 32 + index * 10, 7.6f, regular, Ink);
        DrawText(canvas, date.ToString("dd/MM/yyyy", Culture), x + 9, top + 59, 7.5f, semibold, Muted);
    }

    private static void DrawManagementCoverage(SKCanvas canvas, VacationManagementGoalResult goal,
        IReadOnlyList<CoveragePresentationRow> rows, SKTypeface regular, SKTypeface semibold, SKTypeface bold)
    {
        DrawText(canvas, "Cobertura gestionada · continuación", Margin, 166, 14, bold, Navy);
        var intro = $"El alcance general del responsable ya cuenta con {VacationAlertPresentation.DayCount(goal.TotalEligibleCoverageDays)} de cobertura dentro del ciclo. Esta cobertura ya fue considerada al determinar la planificación adicional requerida; no necesitas volver a planificar estos días. Corresponde al alcance general, no solo a colaboradores prioritarios.";
        var introLines = WrapLines(intro, PageWidth - 2 * Margin, 8.5f, regular);
        var y = 184f;
        foreach (var line in introLines) { DrawText(canvas, line, Margin, y, 8.5f, regular, Ink); y += 12; }
        y += 8;
        foreach (var row in rows)
        {
            DrawSurfaceCard(canvas, new SKRect(Margin, y, PageWidth - Margin, y + 42), PaleBlue, Rule);
            DrawText(canvas, $"{row.Name} ({row.EmployeeId})", Margin + 10, y + 16, 8.7f, semibold, Navy);
            DrawText(canvas, VacationAlertPresentation.DayCount(row.Days), PageWidth - Margin - 10, y + 16, 8.7f, bold, Navy, SKTextAlign.Right);
            var detail = string.Join(" · ", row.Items.Select(item => $"{item.StartDate:dd/MM}-{item.EndDate:dd/MM} ({Days(item.Days)} d)"));
            var detailLines = WrapLines(detail, PageWidth - 2 * Margin - 20, 7.5f, regular);
            for (var index = 0; index < detailLines.Count && index < 2; index++)
                DrawText(canvas, detailLines[index], Margin + 10, y + 29 + index * 9, 7.5f, regular, Muted);
            y += 48;
        }
    }

    private static void DrawManagementCoverageInline(SKCanvas canvas, VacationManagementGoalResult goal,
        IReadOnlyList<CoveragePresentationRow> rows, float top,
        SKTypeface regular, SKTypeface semibold, SKTypeface bold)
    {
        if (rows.Count == 0) return;
        DrawText(canvas, $"¿Cuánto tengo gestionado actualmente? · {VacationAlertPresentation.DayCount(goal.TotalEligibleCoverageDays)}",
            Margin, top + 10, 10.5f, bold, Navy);
        var note = "Esta cobertura del alcance general ya se consideró en la planificación requerida. No necesitas volver a planificar estos días.";
        var noteLines = WrapLines(note, PageWidth - 2 * Margin, 7.2f, regular);
        var y = top + 22;
        foreach (var line in noteLines) { DrawText(canvas, line, Margin, y, 7.2f, regular, Muted); y += 9; }
        y += 2;
        foreach (var row in rows)
        {
            DrawText(canvas, row.Name, Margin + 2, y + 8, 7.5f, semibold, Ink);
            DrawText(canvas, $"{Days(row.Days)} d", PageWidth - Margin, y + 8, 7.5f, bold, Navy, SKTextAlign.Right);
            var ranges = string.Join(" · ", row.Items.Select(item => $"{item.StartDate:dd/MM}–{item.EndDate:dd/MM}"));
            DrawText(canvas, ranges, Margin + 2, y + 17, 6.8f, regular, Muted);
            y += 21;
        }
    }

    private static List<CoveragePresentationRow> BuildCoverageRows(VacationAlertApproverReport report)
    {
        var coverageSource = report.CoberturaGestionada.Count > 0
            ? report.CoberturaGestionada
            : report.ObjetivoGestion?.Coverage.Where(item => item.DaysWithinPlanningHorizon > 0m)
                .Select(item => new VacationAlertCoverageReport(item.EmployeeId,
                    report.Colaboradores.FirstOrDefault(employee => employee.EmployeeId == item.EmployeeId)?.FullName
                        ?? $"Colaborador {item.EmployeeId}", item.StartDate, item.EndDate, item.DaysWithinPlanningHorizon)).ToList() ?? [];
        return coverageSource.GroupBy(item => item.EmployeeId)
            .Select(group => new CoveragePresentationRow(group.Key, group.First().FullName,
                group.Sum(item => item.Days), group.OrderBy(item => item.StartDate).ToList()))
            .OrderByDescending(item => item.Days)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void DrawPlanningContinuation(SKCanvas canvas, IReadOnlyList<VacationAlertPlanningRow> rows,
        SKTypeface regular, SKTypeface semibold, SKTypeface bold)
    {
        DrawText(canvas, "¿A quién debo planificar? · Continuación", Margin, 166, 14, bold, Navy);
        var y = 183f;
        foreach (var row in rows)
        {
            DrawSurfaceCard(canvas, new SKRect(Margin, y, PageWidth - Margin, y + 28), SKColors.White, Rule);
            DrawText(canvas, row.Collaborator, Margin + 10, y + 18, 8.6f, regular, Ink);
            DrawText(canvas, row.Priority, 322, y + 18, 8f, regular, Muted);
            DrawText(canvas, Days(row.Days), 436, y + 18, 8.5f, semibold, Navy, SKTextAlign.Right);
            DrawText(canvas, row.DueDate?.ToString("dd/MM/yyyy", Culture) ?? "—", PageWidth - Margin - 10,
                y + 18, 8f, regular, Ink, SKTextAlign.Right);
            y += 31;
        }
    }

    private static void DrawOtherSituations(SKCanvas canvas, VacationAlertApproverReport report,
        IReadOnlyList<VacationAlertPlanningRow> followUp, float top,
        SKTypeface regular, SKTypeface semibold, SKTypeface bold)
    {
        DrawText(canvas, "¿Qué otras situaciones debo revisar?", Margin, top, 15, bold, Navy);
        var actions = report.Colaboradores.SelectMany(employee => employee.Acciones.Select(action => (employee, action))).ToList();
        var review = actions.Count(item => item.action.RequiereConciliacion);
        var overdue = actions.Count(item => !item.action.RequiereConciliacion && item.action.PendienteFueraFecha);
        var approval = actions.Count(item => !item.action.RequiereConciliacion && !item.action.PendienteFueraFecha
            && item.action.VacationIds.Count > 0 && !IsApproved(item.action.Estado));
        var noRequest = actions.Count(item => item.action.PlanIds.Count > 0 && item.action.VacationIds.Count == 0);
        var counts = new[] { ("Fuera de fecha", overdue), ("Requieren revisión", review),
            ("Pendientes de aprobación", approval), ("Planes sin solicitud", noRequest) };
        var y = top + 15;
        foreach (var (label, count) in counts)
        {
            DrawSurfaceCard(canvas, new SKRect(Margin, y, PageWidth - Margin, y + 28), PaleBlue, Rule);
            DrawText(canvas, label, Margin + 10, y + 18, 8.8f, regular, Ink);
            DrawText(canvas, count.ToString(Culture), PageWidth - Margin - 10, y + 18, 9, semibold, Navy, SKTextAlign.Right);
            y += 34;
        }

        if (report.Bloqueados.Count > 0)
        {
            DrawText(canvas, $"Saldos por confirmar: {report.Bloqueados.Count}. Revisa el detalle de validación en las páginas siguientes.",
                Margin, y + 12, 8.2f, regular, Ink);
            y += 22;
        }

        if (report.ObjetivoGestion is not null)
        {
            DrawText(canvas, "Seguimiento preventivo · no suma a la planificación requerida", Margin, y + 14, 11, bold, new SKColor(169, 104, 0));
            y += 22;
            if (followUp.Count == 0)
                DrawText(canvas, "No hay colaboradores en seguimiento preventivo.", Margin + 4, y + 12, 8.2f, regular, Muted);
            foreach (var row in followUp)
            {
                DrawSurfaceCard(canvas, new SKRect(Margin, y, PageWidth - Margin, y + 26), new SKColor(255, 247, 230), Rule);
                DrawText(canvas, row.Collaborator, Margin + 9, y + 17, 8.2f, regular, Ink);
                DrawText(canvas, $"{Days(row.Days)} d · {row.DueDate?.ToString("dd/MM/yyyy", Culture) ?? "Sin fecha"}",
                    PageWidth - Margin - 9, y + 17, 8.2f, semibold, Navy, SKTextAlign.Right);
                y += 30;
            }
        }
        DrawText(canvas, "El detalle de planes y solicitudes está en las páginas de cada colaborador.", Margin,
            PageHeight - 48, 7.5f, regular, Muted);
    }

    private static void DrawFollowUpContinuation(SKCanvas canvas, IReadOnlyList<VacationAlertPlanningRow> rows,
        float top, SKTypeface regular, SKTypeface semibold, SKTypeface bold)
    {
        DrawText(canvas, "Seguimiento preventivo · continuación", Margin, top, 14, bold, Navy);
        var y = top + 18;
        foreach (var row in rows)
        {
            var names = WrapLines(row.Collaborator, 300, 8.5f, regular);
            var height = Math.Max(27f, names.Count * 11f + 12f);
            DrawSurfaceCard(canvas, new SKRect(Margin, y, PageWidth - Margin, y + height), PaleBlue, Rule);
            for (var index = 0; index < names.Count; index++)
                DrawText(canvas, names[index], Margin + 9, y + 13 + index * 11, 8.5f, regular, Ink);
            DrawText(canvas, $"{Days(row.Days)} d · {row.DueDate?.ToString("dd/MM/yyyy", Culture) ?? "Sin fecha"}",
                PageWidth - Margin - 9, y + 17, 8.3f, semibold, Navy, SKTextAlign.Right);
            y += height + 4;
        }
    }

    private static void DrawQuarterlyAndMethodology(SKCanvas canvas, VacationAlertApproverReport report,
        float top, SKTypeface regular, SKTypeface bold)
    {
        DrawText(canvas, "¿Cómo va mi cumplimiento trimestral?", Margin, top, 15, bold, Navy);
        var y = top + 22;
        if (report.NecesidadTrimestralDisponible)
        {
            var needed = report.NecesidadTrimestral;
            var covered = report.CoberturaOficialTrimestral;
            DrawText(canvas, $"Necesidad crítica: {VacationAlertPresentation.DayCount(needed)}   ·   Cubiertos: {VacationAlertPresentation.DayCount(covered)}   ·   Pendiente del indicador: {VacationAlertPresentation.DayCount(report.PendientePlanificacionTrimestral)}",
                Margin, y, 8.6f, regular, Ink);
            y += 15;
            y = DrawQuarterBar(canvas, "Planificación", report.DiasPlanificadosTrimestral, needed, y, regular, bold);
            y = DrawQuarterBar(canvas, "Registro Buk", report.DiasSolicitadosBukTrimestral, needed, y, regular, bold);
            y = DrawQuarterBar(canvas, "Goce efectivo", report.CumplimientoOficialTrimestral, needed, y, regular, bold);
            var note = "Los indicadores corresponden a la necesidad crítica trimestral; no representan días adicionales a la planificación requerida.";
            var noteLines = WrapLines(note, PageWidth - 2 * Margin, 8.2f, regular);
            foreach (var line in noteLines) { DrawText(canvas, line, Margin, y + 3, 8.2f, regular, Muted); y += 11; }
        }
        else
        {
            DrawText(canvas, "Los indicadores oficiales no están disponibles para todo el alcance del informe.", Margin, y, 8.5f, regular, Muted);
            y += 20;
        }

        y += 20;
        DrawText(canvas, "¿Cómo se determina el objetivo de gestión?", Margin, y, 15, bold, Navy);
        y += 22;
        var goal = report.ObjetivoGestion;
        if (goal is null)
        {
            DrawText(canvas, report.ObjetivoGestionNoDisponible ?? "El objetivo no está disponible.", Margin, y, 8.3f, regular, Ink);
            return;
        }

        var rate = goal.RateVersion.Percentage.ToString("P0", Culture);
        var lines = new[]
        {
            $"Tasa gerencial vigente: {rate}. La meta teórica del ciclo es {VacationAlertPresentation.DayCount(goal.ConsumptionTargetDays)}, según el derecho anual elegible y la ventana de planificación.",
            $"Días ya gestionados dentro del horizonte: {VacationAlertPresentation.DayCount(goal.TotalEligibleCoverageDays)}. La necesidad crítica y preventiva se cubre primero; el faltante prioritario es {VacationAlertPresentation.DayCount(goal.PriorityGapDays)}.",
            $"La planificación requerida es {VacationAlertPresentation.DayCount(goal.PendingPlanningDays)}: el motor toma el mayor entre la brecha prioritaria ({Days(goal.PriorityGapDays)}) y la brecha de la meta gerencial ({Days(goal.GeneralGapDays)}).",
            $"El pendiente del indicador trimestral ({VacationAlertPresentation.DayCount(report.PendientePlanificacionTrimestral)}) usa el corte oficial del trimestre. Su ventana y denominador son distintos a los del objetivo dinámico; no se suman entre sí.",
            $"Seguimiento preventivo fuera del horizonte: {VacationAlertPresentation.DayCount(goal.FollowUpNeeds.Sum(item => item.PendingDays))}. Son monitoreo futuro y no forman parte de la planificación requerida."
        };
        foreach (var value in lines)
        {
            foreach (var line in WrapLines(value, PageWidth - 2 * Margin - 14, 8.2f, regular))
            {
                DrawText(canvas, line, Margin + 7, y, 8.2f, regular, Ink);
                y += 12;
            }
            y += 7;
        }
    }

    private static float DrawQuarterBar(SKCanvas canvas, string label, decimal value, decimal target,
        float y, SKTypeface regular, SKTypeface bold)
    {
        var percent = target <= 0m ? 0m : Math.Clamp(decimal.Round(value / target * 100m, 1), 0m, 100m);
        DrawText(canvas, label, Margin, y + 8, 8.3f, bold, Ink);
        DrawText(canvas, $"{Days(value)} / {Days(target)} d · {percent:0.#}%", PageWidth - Margin, y + 8, 8.3f, regular, Muted, SKTextAlign.Right);
        DrawProgress(canvas, Margin, y + 15, PageWidth - 2 * Margin, (float)percent, Navy);
        return y + 34;
    }
    private static void DrawEmployeeCards(SKCanvas canvas, IReadOnlyList<VacationAlertEmployeeReport> rows,
        float top, DateOnly planningDeadline, DateOnly registryDeadline,
        SKTypeface regular, SKTypeface semibold, SKTypeface bold, bool showEmptyState)
    {
        DrawText(canvas, "¿Qué colaboradores requieren atención?", Margin, top, 13, bold, Navy);
        var y = top + 18;
        string? lastSection = null;
        foreach (var employee in rows)
        {
            if (!string.Equals(lastSection, employee.Seccion, StringComparison.Ordinal))
            {
                DrawText(canvas, SectionQuestion(employee.Seccion), Margin, y + 12, 10f, semibold, Navy);
                y += 18;
                lastSection = employee.Seccion;
            }

            y += DrawEmployeeCard(canvas, employee, y, planningDeadline, registryDeadline,
                regular, semibold, bold) + 8;
        }

        if (showEmptyState)
            DrawText(canvas, "No hay colaboradores que requieran atenci\u00F3n en este alcance.", Margin + 8, y + 12, 9, regular, Muted);
    }

    private static string SectionQuestion(string section) => section switch
    {
        "Tu situación vacacional" => "¿Cuál es mi situación vacacional?",
        "Tu equipo directo" => "¿Qué colaboradores de mi equipo directo requieren atención?",
        "Equipos bajo tu supervisión" => "¿Qué colaboradores de mi supervisión indirecta requieren atención?",
        _ => section
    };

    private static float DrawEmployeeCard(SKCanvas canvas, VacationAlertEmployeeReport employee, float top,
        DateOnly planningDeadline, DateOnly registryDeadline,
        SKTypeface regular, SKTypeface semibold, SKTypeface bold)
    {
        const float horizontalPadding = 13f;
        const float nameSize = 10.3f;
        const float nameLineHeight = 13f;
        const float actionTitleSize = 8.1f;
        const float actionTextSize = 7.8f;
        const float actionLineHeight = 10f;
        var cardWidth = PageWidth - 2 * Margin;
        var contentX = Margin + horizontalPadding;
        var contentWidth = cardWidth - 26f;
        var priority = VacationAlertRiskClass.Label(employee.Risk.Clasificacion);
        var priorityWidth = PillWidth(priority, 7.2f, semibold);
        var nameLines = WrapLines(employee.FullName, contentWidth - priorityWidth - 14, nameSize, bold);
        var headerHeight = Math.Max(23f, nameLines.Count * nameLineHeight + 5f);
        var height = headerHeight + 15f;
        var indirect = employee.Seccion.StartsWith("Equipos", StringComparison.Ordinal);
        if (indirect) height += 14f;

        if (employee.Risk.DiasRiesgo > 0m)
            height += 9f + 26f + 26f + 26f;

        if (employee.Acciones.Count == 0)
        {
            var followUpLines = WrapLines(FollowUpInstruction(employee, planningDeadline), contentWidth - 8, 8f, regular);
            height += 8f + followUpLines.Count * 11f + 8f;
        }
        else
        {
            foreach (var action in employee.Acciones)
                height += MeasureActionHeight(employee, action, registryDeadline, contentWidth - 8,
                    regular, semibold, actionTitleSize, actionTextSize, actionLineHeight) + 7f;
        }

        height += 12f;
        DrawSurfaceCard(canvas, new SKRect(Margin, top, PageWidth - Margin, top + height), SKColors.White, Rule);
        var y = top + 11f;
        for (var index = 0; index < nameLines.Count; index++)
            DrawText(canvas, nameLines[index], contentX, y + 11 + index * nameLineHeight,
                nameSize, bold, Navy);
        DrawPill(canvas, priority, PageWidth - Margin - 13f - priorityWidth, y + 1,
            priorityWidth, PriorityColor(employee.Risk.Clasificacion), semibold);
        y += headerHeight + 4f;

        if (indirect)
        {
            DrawText(canvas, "Responsable directo: " + (employee.ResponsableDirectoNombre ?? "Por confirmar"),
                contentX, y + 8, 7.8f, regular, Muted);
            y += 14f;
        }

        if (employee.Risk.DiasRiesgo > 0m)
        {
            var risk = employee.Risk;
            var next = risk.Periodos.Where(period => period.VenceEl.HasValue)
                .Select(period => period.VenceEl!.Value).DefaultIfEmpty().Min();
            var firstWidth = contentWidth / 3f;
            DrawMetric(canvas, "D\u00EDas vencidos", Days(risk.DiasVencidos) + " d",
                contentX, y, firstWidth, regular, bold);
            DrawMetric(canvas, "D\u00EDas por vencer", Days(risk.DiasCriticos + risk.DiasAltos) + " d",
                contentX + firstWidth, y, firstWidth, regular, bold);
            DrawMetric(canvas, "Pr\u00F3ximo vencimiento", next == default ? "Sin fecha" : next.ToString("dd/MM/yyyy", Culture),
                contentX + 2 * firstWidth, y, firstWidth, regular, bold);
            y += 26f;

            var thirdWidth = contentWidth / 3f;
            DrawMetric(canvas, "D\u00EDas planificados", Days(risk.DiasPlanificadosValidos) + " d",
                contentX, y, thirdWidth, regular, semibold);
            DrawMetric(canvas, "D\u00EDas solicitados", Days(risk.DiasRegistradosBuk) + " d",
                contentX + thirdWidth, y, thirdWidth, regular, semibold);
            DrawMetric(canvas, "Pendientes de aprobaci\u00F3n",
                Days(Math.Max(0m, risk.DiasRegistradosBuk - risk.DiasAprobadosBuk)) + " d",
                contentX + 2 * thirdWidth, y, thirdWidth, regular, semibold);
            y += 26f;

            DrawMetric(canvas, "D\u00EDas por planificar", Days(risk.DiasPendientes) + " d",
                contentX, y, thirdWidth, regular, semibold);
            var progressX = contentX + thirdWidth;
            var progressWidth = contentWidth - thirdWidth;
            DrawText(canvas, $"Cobertura {Days(risk.CoberturaUnica)} de {VacationAlertPresentation.DayCount(risk.DiasRiesgo)}",
                progressX, y + 8, 7.7f, regular, Muted);

            var progress = (float)Math.Clamp(risk.CoberturaUnica / risk.DiasRiesgo * 100m, 0m, 100m);
            DrawProgress(canvas, progressX, y + 14, progressWidth, progress, ProgressColor(employee));
            y += 26f;
        }

        if (employee.Acciones.Count == 0)
        {
            var lines = WrapLines(FollowUpInstruction(employee, planningDeadline), contentWidth - 8, 8f, regular);
            y += 4f;
            foreach (var line in lines)
            {
                DrawText(canvas, line, contentX + 2, y + 9, 8f, semibold, new SKColor(169, 104, 0));
                y += 11f;
            }
        }
        else
        {
            foreach (var action in employee.Acciones)
            {
                y += 3f;
                y += DrawActionBlock(canvas, employee, action, registryDeadline,
                    contentX, y, contentWidth, regular, semibold, actionTitleSize, actionTextSize, actionLineHeight);
                y += 4f;
            }
        }

        return height;
    }

    private static float DrawActionBlock(SKCanvas canvas, VacationAlertEmployeeReport employee,
        VacationAlertActionItem action, DateOnly registryDeadline, float x, float top, float width,
        SKTypeface regular, SKTypeface semibold, float titleSize, float textSize, float lineHeight)
    {
        var (label, color, fill) = ActionStyle(action);
        var title = $"{label}  \u00B7  {action.Inicio:dd/MM/yyyy}\u2013{action.Fin:dd/MM/yyyy}  \u00B7  {VacationAlertPresentation.DayCount(action.Dias)}";
        var titleLines = WrapLines(title, width - 22, titleSize, semibold);
        var instructionLines = WrapLines(ActionInstruction(employee, action, registryDeadline),
            width - 22, textSize, regular);
        var height = 7f + titleLines.Count * lineHeight + 2f + instructionLines.Count * lineHeight + 6f;
        using (var paint = new SKPaint { Color = fill, IsAntialias = true })
            canvas.DrawRoundRect(new SKRect(x, top, x + width, top + height), 5, 5, paint);
        using (var border = new SKPaint { Color = Rule, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.7f })
            canvas.DrawRoundRect(new SKRect(x, top, x + width, top + height), 5, 5, border);
        using (var stripe = new SKPaint { Color = color, IsAntialias = true })
            canvas.DrawRoundRect(new SKRect(x, top + 4, x + 3, top + height - 4), 1.5f, 1.5f, stripe);

        var lineY = top + 7;
        foreach (var line in titleLines)
        {
            DrawText(canvas, line, x + 11, lineY + titleSize, titleSize, semibold, color);
            lineY += lineHeight;
        }
        lineY += 2;
        foreach (var line in instructionLines)
        {
            DrawText(canvas, line, x + 11, lineY + textSize, textSize, regular, Ink);
            lineY += lineHeight;
        }
        return height;
    }

    private static float MeasureActionHeight(VacationAlertEmployeeReport employee, VacationAlertActionItem action,
        DateOnly registryDeadline, float width, SKTypeface regular, SKTypeface semibold,
        float titleSize, float textSize, float lineHeight)
    {
        var (label, _, _) = ActionStyle(action);
        var title = $"{label}  \u00B7  {action.Inicio:dd/MM/yyyy}\u2013{action.Fin:dd/MM/yyyy}  \u00B7  {VacationAlertPresentation.DayCount(action.Dias)}";
        return 7f
            + WrapLines(title, width - 22, titleSize, semibold).Count * lineHeight
            + 2f
            + WrapLines(ActionInstruction(employee, action, registryDeadline), width - 22, textSize, regular).Count * lineHeight
            + 6f;
    }

    private static void DrawMetric(SKCanvas canvas, string label, string value, float x, float top,
        float width, SKTypeface regular, SKTypeface valueFace)
    {
        DrawText(canvas, label, x, top + 8, 7.2f, regular, Muted);
        DrawText(canvas, value, x, top + 22, 10.3f, valueFace, Ink);
        using var line = new SKPaint { Color = Rule, StrokeWidth = 0.5f };
        canvas.DrawLine(x, top + 25, x + width - 10, top + 25, line);
    }
    private static void DrawBlockedDetails(SKCanvas canvas, IReadOnlyList<VacationAlertBlockedReport> rows,
        float top, SKTypeface regular, SKTypeface bold)
    {
        DrawText(canvas, "Vacaciones por confirmar", Margin, top, 14, bold, Navy);
        DrawText(canvas, "Confirma el saldo de estas personas antes de definir fechas o registrar solicitudes.",
            Margin, top + 20, 8.5f, regular, Muted);
        var y = top + 43;
        foreach (var employee in rows)
        {
            DrawCard(canvas, new SKRect(Margin, y, PageWidth - Margin, y + 34), PalePink);
            DrawText(canvas, employee.FullName, Margin + 10, y + 14, 8, bold, Ink);
            DrawText(canvas, "Confirmar saldo con Remuneraciones", Margin + 10, y + 26, 7.3f, regular, Muted);
            y += 39;
        }
    }
    private static List<IReadOnlyList<VacationAlertEmployeeReport>> PaginateEmployees(
        VacationAlertApproverReport report,
        DateOnly planningDeadline, DateOnly registryDeadline,
        SKTypeface regular, SKTypeface semibold, SKTypeface bold)
    {
        var pages = new List<IReadOnlyList<VacationAlertEmployeeReport>>();
        var current = new List<VacationAlertEmployeeReport>();
        var pageTop = 158f;
        var cursor = pageTop + 18f;
        string? lastSection = null;
        const float bottom = PageHeight - 44f;
        var fullPageCapacity = bottom - (158f + 18f + 18f);

        foreach (var source in report.Colaboradores)
        {
            foreach (var employee in SplitOversizedEmployee(source, fullPageCapacity, planningDeadline, registryDeadline,
                         regular, semibold, bold))
            {
                var cardHeight = MeasureEmployeeCardHeight(employee, planningDeadline, registryDeadline, regular, semibold, bold);
                var sectionHeight = string.Equals(lastSection, employee.Seccion, StringComparison.Ordinal) ? 0f : 18f;
                if (cursor + sectionHeight + cardHeight > bottom)
                {
                    if (current.Count > 0)
                    {
                        pages.Add(current);
                        current = [];
                        pageTop = 158f;
                        cursor = pageTop + 18f;
                        lastSection = null;
                        sectionHeight = 18f;
                    }
                }

                current.Add(employee);
                cursor += sectionHeight + cardHeight + 8f;
                lastSection = employee.Seccion;
            }
        }

        if (current.Count > 0 || pages.Count == 0) pages.Add(current);
        return pages;
    }

    private static float MeasureGoalSummaryBottom(VacationAlertApproverReport report, SKTypeface regular)
    {
        var goal = report.ObjetivoGestion!;
        var top = report.NecesidadTrimestralDisponible ? 292f : 178f;
        var overdue = goal.PriorityNeeds.Where(item => item.Status == VacationManagementPriorityStatus.Overdue).Sum(item => item.PendingDays);
        var critical = goal.PriorityNeeds.Where(item => item.Status == VacationManagementPriorityStatus.InPlanningHorizon).Sum(item => item.PendingDays);
        var preventive = goal.PriorityNeeds.Where(item => item.Status == VacationManagementPriorityStatus.Preventive).Sum(item => item.PendingDays);
        var priority = $"Prioridad: vencidos {Days(overdue)} d · críticos {Days(critical)} d · altos preventivos {Days(preventive)} d · altos de seguimiento {Days(goal.FollowUpNeeds.Sum(item => item.PendingDays))} d.";
        var additional = goal.AdditionalNonPriorityDays > 0m
            ? $"Además, se requieren {VacationAlertPresentation.DayCount(goal.AdditionalNonPriorityDays)} de otros colaboradores con derechos elegibles; revisar en Planificación."
            : "La necesidad prioritaria cubre el objetivo gerencial; no se requieren días adicionales.";
        var named = goal.AdditionalRecommendations.Count == 0 ? string.Empty
            : $"Opciones adicionales: {string.Join(" · ", goal.AdditionalRecommendations.Select(item => $"{item.EmployeeName ?? $"Colaborador {item.EmployeeId}"}: {Days(item.Days)} d"))}";
        var overlap = HasRecommendationFollowUpOverlap(goal)
            ? "Las personas sugeridas que también aparecen en seguimiento preventivo corresponden a los mismos saldos; no son días adicionales."
            : string.Empty;
        var lines = WrapLines(priority, PageWidth - 2 * Margin, 8f, regular).Count
            + WrapLines(additional, PageWidth - 2 * Margin, 8f, regular).Count
            + WrapLines(named, PageWidth - 2 * Margin, 8f, regular).Count
            + WrapLines(overlap, PageWidth - 2 * Margin, 7.5f, regular).Count;
        return top + 29f + lines * 11f + 5f;
    }

    private static bool HasRecommendationFollowUpOverlap(VacationManagementGoalResult goal)
    {
        var followUpEmployeeIds = goal.FollowUpNeeds.Select(item => item.EmployeeId).ToHashSet();
        return goal.AdditionalRecommendations.Any(item => followUpEmployeeIds.Contains(item.EmployeeId));
    }
    private static IEnumerable<VacationAlertEmployeeReport> SplitOversizedEmployee(
        VacationAlertEmployeeReport employee, float maxCardHeight, DateOnly planningDeadline, DateOnly registryDeadline,
        SKTypeface regular, SKTypeface semibold, SKTypeface bold)
    {
        if (MeasureEmployeeCardHeight(employee, planningDeadline, registryDeadline, regular, semibold, bold) <= maxCardHeight
            || employee.Acciones.Count == 0)
        {
            yield return employee;
            yield break;
        }

        var currentActions = new List<VacationAlertActionItem>();
        foreach (var action in employee.Acciones)
        {
            var candidate = employee with { Acciones = currentActions.Append(action).ToList() };
            if (currentActions.Count > 0
                && MeasureEmployeeCardHeight(candidate, planningDeadline, registryDeadline, regular, semibold, bold) > maxCardHeight)
            {
                yield return employee with { Acciones = currentActions.ToList() };
                currentActions.Clear();
            }
            currentActions.Add(action);
        }
        if (currentActions.Count > 0)
            yield return employee with { Acciones = currentActions.ToList() };
    }

    private static float MeasureEmployeeCardHeight(VacationAlertEmployeeReport employee, DateOnly planningDeadline, DateOnly registryDeadline,
        SKTypeface regular, SKTypeface semibold, SKTypeface bold)
    {
        const float horizontalPadding = 13f;
        const float nameSize = 10.3f;
        const float nameLineHeight = 13f;
        const float actionTitleSize = 8.1f;
        const float actionTextSize = 7.8f;
        const float actionLineHeight = 10f;
        var cardWidth = PageWidth - 2 * Margin;
        var contentWidth = cardWidth - 2 * horizontalPadding;
        var priorityWidth = PillWidth(VacationAlertRiskClass.Label(employee.Risk.Clasificacion), 7.2f, semibold);
        var nameLines = WrapLines(employee.FullName, contentWidth - priorityWidth - 14, nameSize, bold);
        var height = Math.Max(23f, nameLines.Count * nameLineHeight + 5f) + 15f;
        if (employee.Seccion.StartsWith("Equipos", StringComparison.Ordinal)) height += 14f;
        if (employee.Risk.DiasRiesgo > 0m) height += 9f + 26f + 26f + 26f;

        if (employee.Acciones.Count == 0)
            height += 8f + WrapLines(FollowUpInstruction(employee, planningDeadline),
                contentWidth - 8, 8f, regular).Count * 11f + 8f;
        else
            foreach (var action in employee.Acciones)
                height += MeasureActionHeight(employee, action, registryDeadline,
                    contentWidth - 8, regular, semibold, actionTitleSize, actionTextSize, actionLineHeight) + 7f;

        return height + 12f;
    }

    private static SKColor ProgressColor(VacationAlertEmployeeReport employee)
    {
        if (employee.Acciones.Any(action => action.RequiereConciliacion)) return new SKColor(180, 35, 50);
        if (employee.Acciones.Any(action => action.PendienteFueraFecha)) return new SKColor(169, 104, 0);
        if (employee.Acciones.Any(action => action.VacationIds.Count > 0 && !IsApproved(action.Estado))) return Navy;
        if (employee.Acciones.Any(action => action.PlanIds.Count > 0 && action.VacationIds.Count == 0)) return new SKColor(169, 104, 0);
        if (employee.Risk.DiasRiesgo > 0m
            && employee.Risk.CoberturaUnica >= employee.Risk.DiasRiesgo
            && employee.Acciones.Count > 0
            && employee.Acciones.All(action => action.DescansoCompletado)) return new SKColor(22, 128, 74);
        return Navy;
    }
    private static void DrawFooter(SKCanvas canvas, int page, int totalPages, SKTypeface regular)
    {
        using var line = new SKPaint { Color = Rule, StrokeWidth = 1 };
        canvas.DrawLine(Margin, PageHeight - 38, PageWidth - Margin, PageHeight - 38, line);
        DrawText(canvas, "iBr EKOS · Remuneraciones", Margin, PageHeight - 22, 8, regular, Muted);
        DrawText(canvas, $"Página {page} de {totalPages}", PageWidth - Margin, PageHeight - 22, 8, regular, Muted, SKTextAlign.Right);
    }

    private static void DrawCard(SKCanvas canvas, SKRect rect, SKColor color)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        canvas.DrawRoundRect(rect, 7, 7, paint);
    }

    private static void DrawSurfaceCard(SKCanvas canvas, SKRect rect, SKColor fill, SKColor borderColor)
    {
        using var fillPaint = new SKPaint { Color = fill, IsAntialias = true };
        canvas.DrawRoundRect(rect, 9, 9, fillPaint);
        using var borderPaint = new SKPaint
        {
            Color = borderColor,
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 0.8f
        };
        canvas.DrawRoundRect(rect, 9, 9, borderPaint);
    }

    private static void DrawText(SKCanvas canvas, string value, float x, float y, float size,
        SKTypeface typeface, SKColor color, SKTextAlign align = SKTextAlign.Left)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        using var font = new SKFont(typeface, size);
        canvas.DrawText(value, x, y, align, font, paint);
    }

    private static string FollowUpInstruction(VacationAlertEmployeeReport employee, DateOnly planningDeadline) => employee.Seccion switch
    {
        "Tu situación vacacional" => $"Consulta tus fechas desde tu perfil; {employee.ResponsableDirectoNombre ?? "tu responsable"} gestiona tus aprobaciones.",
        "Equipos bajo tu supervisión" => $"Pide a {employee.ResponsableDirectoNombre ?? "la persona responsable"} que acuerde fechas y registre el plan antes del día {planningDeadline:dd}.",
        _ => $"Acuerda fechas con la persona y regístralas en Control de Vacaciones antes del día {planningDeadline:dd}."
    };

    private static string ActionInstruction(VacationAlertEmployeeReport employee, VacationAlertActionItem action, DateOnly registryDeadline)
    {
        if (action.ProgresoSolicitud == VacationAlertRequestProgress.PartiallyAccounted)
            return $"Goce contabilizado: {VacationAlertPresentation.DayCount(action.DiasGoceEfectivo)} de {VacationAlertPresentation.DayCount(action.DiasSolicitadosAprobados)}. Verifica la contabilizaci\u00F3n del saldo restante.";
        if (action.ProgresoSolicitud == VacationAlertRequestProgress.InProgress)
            return "El per\u00EDodo aprobado est\u00E1 en curso. Confirma el registro del goce cuando finalice.";
        if (action.ProgresoSolicitud == VacationAlertRequestProgress.AwaitingAccounting)
            return "Las fechas aprobadas ya pasaron y el goce a\u00FAn no aparece contabilizado. Verifica si se disfrut\u00F3 y regulariza el registro.";
        if (action.PendienteFueraFecha && employee.Seccion.EndsWith("vacacional", StringComparison.Ordinal))
            return $"Tu solicitud está pendiente fuera de fecha. Confirma si gozaste las vacaciones y contacta a {employee.ResponsableDirectoNombre ?? "tu responsable"} para regularizar su estado en Buk.";
        if (action.PendienteFueraFecha && employee.Seccion.StartsWith("Equipos", StringComparison.Ordinal))
            return $"La solicitud está pendiente fuera de fecha. Confirma con {employee.ResponsableDirectoNombre ?? "la persona responsable"} si el colaborador disfrutó las vacaciones y pide regularizar su estado en Buk.";
        if (employee.Seccion == "Tu situación vacacional")
            return $"Consulta la solicitud desde tu perfil; {employee.ResponsableDirectoNombre ?? "tu responsable"} gestiona su aprobación.";
        if (employee.Seccion == "Equipos bajo tu supervisión")
        {
            if (action.PendienteFueraFecha)
                return $"Solicitud pendiente fuera de fecha. Confirma con {employee.ResponsableDirectoNombre ?? "la persona responsable"} si el colaborador disfrutó las vacaciones y pide regularizar su estado en Buk.";
            if (action.ProgresoSolicitud == VacationAlertRequestProgress.FullyAccounted)
                return $"El goce de {VacationAlertPresentation.DayCount(action.DiasGoceEfectivo)} está contabilizado; conserva actualizado el registro en Buk.";
            return string.Equals(action.Estado, "approved", StringComparison.OrdinalIgnoreCase)
                ? action.ProgresoSolicitud == VacationAlertRequestProgress.PartiallyAccounted
                    ? $"Goce contabilizado: {VacationAlertPresentation.DayCount(action.DiasGoceEfectivo)} de {VacationAlertPresentation.DayCount(action.DiasSolicitadosAprobados)}. Confirma el registro del saldo restante."
                    : action.ProgresoSolicitud == VacationAlertRequestProgress.InProgress
                        ? "El período aprobado está en curso; confirma el registro del goce cuando finalice."
                        : action.ProgresoSolicitud == VacationAlertRequestProgress.AwaitingAccounting
                            ? "Las fechas aprobadas ya pasaron y el goce aún no aparece contabilizado. Verifica y regulariza el registro."
                    : $"El descanso está aprobado para una fecha futura; confirma con {employee.ResponsableDirectoNombre ?? "la persona responsable"} que el período se mantenga vigente."
                : $"Solicita a {employee.ResponsableDirectoNombre ?? "la persona responsable"} que gestione este período en Buk.";
        }
        if (action.PendienteFueraFecha)
            return "Solicitud pendiente fuera de fecha. Confirma si el colaborador disfrutó las vacaciones y regulariza su estado en Buk.";
        if (action.RequiereConciliacion)
            return "Revisar fechas en Buk y Conciliación de Planificación antes de aprobar.";
        if (action.VacationIds.Count > 0
            && !string.Equals(action.Estado, "approved", StringComparison.OrdinalIgnoreCase))
            return $"Abrir la solicitud en Buk y completar su aprobación antes del {registryDeadline:dd/MM}.";
        if (action.PlanIds.Count > 0 && action.VacationIds.Count == 0)
            return $"Confirmar el período en Control de Vacaciones y registrar la solicitud en Buk antes del {registryDeadline:dd/MM}.";
        if (action.DescansoCompletado)
            return $"La solicitud está aprobada y el goce de {VacationAlertPresentation.DayCount(action.DiasGoceEfectivo)} está contabilizado; conserva el registro actualizado en Buk.";
        if (action.VacationIds.Count > 0 && action.PlanIds.Count > 0)
            return "La solicitud y el plan están vinculados para el mismo período; confirma que se mantengan vigentes.";
        return "Confirmar con la persona la fecha de descanso y registrar la solicitud en Buk.";
    }

    private static (string Label, SKColor Text, SKColor Fill) ActionStyle(VacationAlertActionItem action)
    {
        if (action.RequiereConciliacion) return ("Requiere revisión", new SKColor(180, 35, 50), PalePink);
        if (action.PendienteFueraFecha)
            return (IsPreApproved(action.Estado) ? "Pendiente fuera de fecha · Preaprobada en Buk" : "Pendiente fuera de fecha", new SKColor(169, 104, 0), new SKColor(255, 247, 230));
        if (action.VacationIds.Count > 0 && !IsApproved(action.Estado))
            return (IsPreApproved(action.Estado) ? "Preaprobada en Buk · Pendiente de aprobación" : "Pendiente de aprobación en Buk", Navy, PaleBlue);
        if (action.PlanIds.Count > 0 && action.VacationIds.Count == 0)
            return ("Planificación pendiente", new SKColor(169, 104, 0), new SKColor(255, 247, 230));
        return action.ProgresoSolicitud switch
        {
            VacationAlertRequestProgress.FullyAccounted => (VacationAlertPresentation.ActionStatusLabel(action), new SKColor(22, 128, 74), new SKColor(237, 248, 241)),
            VacationAlertRequestProgress.PartiallyAccounted => (VacationAlertPresentation.ActionStatusLabel(action), new SKColor(169, 104, 0), new SKColor(255, 247, 230)),
            VacationAlertRequestProgress.InProgress => (VacationAlertPresentation.ActionStatusLabel(action), new SKColor(29, 78, 216), new SKColor(238, 244, 255)),
            VacationAlertRequestProgress.AwaitingAccounting => (VacationAlertPresentation.ActionStatusLabel(action), new SKColor(169, 104, 0), new SKColor(255, 247, 230)),
            _ when action.DescansoCompletado => ("Aprobada y gozada", new SKColor(22, 128, 74), new SKColor(237, 248, 241)),
            _ => (VacationAlertPresentation.ActionStatusLabel(action), new SKColor(83, 103, 132), new SKColor(242, 244, 247))
        };
    }

    private static bool IsApproved(string? status) =>
        string.Equals(status, "approved", StringComparison.OrdinalIgnoreCase);

    private static bool IsPreApproved(string? status) =>
        status?.Contains("pre_approved", StringComparison.OrdinalIgnoreCase) == true
        || status?.Contains("pre-approved", StringComparison.OrdinalIgnoreCase) == true;

    private static SKColor PriorityColor(string classification) => classification switch
    {
        VacationAlertRiskClass.Regularizacion or VacationAlertRiskClass.Critico => PalePink,
        VacationAlertRiskClass.Alto => new SKColor(255, 242, 216),
        VacationAlertRiskClass.Acumulado => PaleBlue,
        _ => new SKColor(242, 244, 247)
    };

    private static void DrawPill(SKCanvas canvas, string text, float x, float y, float width, SKColor fill, SKTypeface typeface)
    {
        using var paint = new SKPaint { Color = fill, IsAntialias = true };
        canvas.DrawRoundRect(new SKRect(x, y, x + width, y + 18), 7, 7, paint);
        DrawText(canvas, text, x + width / 2, y + 12, 7.2f, typeface, Navy, SKTextAlign.Center);
    }

    private static float PillWidth(string text, float size, SKTypeface typeface)
    {
        using var paint = new SKPaint();
        using var font = new SKFont(typeface, size);
        return Math.Max(42f, font.MeasureText(text, paint) + 16f);
    }

    private static void DrawProgress(SKCanvas canvas, float x, float y, float width, float percent, SKColor progressColor)
    {
        using var background = new SKPaint { Color = new SKColor(222, 228, 237), IsAntialias = true };
        using var foreground = new SKPaint { Color = progressColor, IsAntialias = true };
        canvas.DrawRoundRect(new SKRect(x, y, x + width, y + 5), 3, 3, background);
        if (percent > 0) canvas.DrawRoundRect(new SKRect(x, y, x + width * percent / 100f, y + 5), 3, 3, foreground);
    }

    private static IReadOnlyList<string> WrapLines(string value, float maxWidth, float size, SKTypeface typeface)
    {
        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var current = string.Empty;
        using var paint = new SKPaint();
        using var font = new SKFont(typeface, size);
        foreach (var word in words)
        {
            var remaining = word;
            if (font.MeasureText(remaining, paint) > maxWidth)
            {
                if (!string.IsNullOrEmpty(current))
                {
                    lines.Add(current);
                    current = string.Empty;
                }

                while (remaining.Length > 1 && font.MeasureText(remaining, paint) > maxWidth)
                {
                    var fit = 1;
                    for (var length = 2; length <= remaining.Length; length++)
                    {
                        if (font.MeasureText(remaining[..length], paint) <= maxWidth) fit = length;
                        else break;
                    }
                    lines.Add(remaining[..fit]);
                    remaining = remaining[fit..];
                }
            }

            var candidate = string.IsNullOrEmpty(current) ? remaining : current + " " + remaining;
            if (!string.IsNullOrEmpty(current) && font.MeasureText(candidate, paint) > maxWidth)
            {
                lines.Add(current);
                current = remaining;
            }
            else current = candidate;
        }
        if (!string.IsNullOrEmpty(current)) lines.Add(current);
        return lines;
    }

    public static byte[] LoadLogo()
    {
        try
        {
            return File.ReadAllBytes(ResolveLogoPath());
        }
        catch (FileNotFoundException)
        {
            using var resource = typeof(VacationAlertPdfBuilder).Assembly
                .GetManifestResourceStream("Ibr.Infrastructure.Vacations.Alerts.ibr-logotipo-azul.png");
            if (resource is null) throw;
            using var buffer = new MemoryStream();
            resource.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    public static byte[] LoadAssistant() => ReadEmbeddedAsset("ibri-guiding.png");

    private static SKTypeface LoadTypeface(string fileName)
    {
        var bytes = ReadEmbeddedAsset(fileName);
        using var data = SKData.CreateCopy(bytes);
        return SKTypeface.FromData(data)
            ?? throw new InvalidOperationException($"No se pudo cargar la fuente Montserrat {fileName}.");
    }

    private static byte[] ReadEmbeddedAsset(string fileName)
    {
        var assembly = typeof(VacationAlertPdfBuilder).Assembly;
        var resourceName = assembly.GetManifestResourceNames()
            .SingleOrDefault(name => name.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase));
        if (resourceName is null)
            throw new FileNotFoundException($"No se encontró el recurso de informe {fileName}.");
        using var resource = assembly.GetManifestResourceStream(resourceName)
            ?? throw new FileNotFoundException($"No se pudo abrir el recurso de informe {fileName}.");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static string ResolveLogoPath()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var deployed = Path.Combine(current.FullName, "wwwroot", "img", "brand", "ibr-logotipo-azul.png");
            if (File.Exists(deployed)) return deployed;
            var source = Path.Combine(current.FullName, "src", "Ibr.Web", "wwwroot", "img", "brand", "ibr-logotipo-azul.png");
            if (File.Exists(source)) return source;
            current = current.Parent;
        }
        throw new FileNotFoundException("No se encontró el logotipo oficial iBr EKOS.");
    }

    private sealed record CoveragePresentationRow(int EmployeeId, string Name, decimal Days,
        IReadOnlyList<VacationAlertCoverageReport> Items);

    private static string Days(decimal days) => days.ToString("0.##", Culture);
    private static string Month(DateOnly month) => month.ToString("MMMM yyyy", Culture);
}

/// <summary>Congela el adjunto del outbox en el HTML ya persistido, sin alterar el esquema vigente.</summary>
internal static class VacationAlertPdfPayloadCodec
{
    private const string MarkerV1 = "<!--IBR_EKOS_PDF_V1:";
    private const string MarkerV2 = "<!--IBR_EKOS_PDF_V2:";

    public static string Embed(string html, byte[] pdf, byte[] logo, byte[] assistant) => html + MarkerV2
        + Convert.ToBase64String(pdf) + "." + Convert.ToBase64String(logo) + "." + Convert.ToBase64String(assistant) + "-->";

    public static (string Html, byte[]? Pdf, byte[]? Logo, byte[]? Assistant) Extract(string storedHtml)
    {
        var startV2 = storedHtml.LastIndexOf(MarkerV2, StringComparison.Ordinal);
        var startV1 = storedHtml.LastIndexOf(MarkerV1, StringComparison.Ordinal);
        var isV2 = startV2 > startV1;
        var start = isV2 ? startV2 : startV1;
        if (start < 0) return (storedHtml, null, null, null);
        var marker = isV2 ? MarkerV2 : MarkerV1;
        var payloadStart = start + marker.Length;
        var end = storedHtml.IndexOf("-->", payloadStart, StringComparison.Ordinal);
        if (end < 0) return (storedHtml, null, null, null);
        var cleanHtml = storedHtml.Remove(start, end + 3 - start);
        try
        {
            var parts = storedHtml[payloadStart..end].Split('.');
            if (parts.Length != (isV2 ? 3 : 2)) return (cleanHtml, null, null, null);
            return (
                cleanHtml,
                Convert.FromBase64String(parts[0]),
                Convert.FromBase64String(parts[1]),
                isV2 ? Convert.FromBase64String(parts[2]) : null);
        }
        catch (FormatException)
        {
            return (cleanHtml, null, null, null);
        }
    }
}

