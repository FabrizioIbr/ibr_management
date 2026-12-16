using Ibr.Application.Vacations.Alerts;
using Ibr.Application.Vacations.ManagementGoals;
using Ibr.Infrastructure.Vacations.Alerts;

namespace Ibr.Tests;

public sealed class VacationManagementGoalCommunicationPreviewTests
{
    [Fact]
    public void Erick_56_day_priority_goal_is_rendered_into_html_and_pdf_previews()
    {
        var goal = new VacationManagementGoalCalculator().Calculate(ErickInput());
        Assert.Equal(56m, goal.PendingPlanningDays);
        Assert.Equal(65m, goal.PriorityGrossDays);
        Assert.Equal(9m, goal.PriorityCoveredDays);
        Assert.Equal(0m, goal.AdditionalNonPriorityDays);
        var categories = VacationAlertPresentation.RequiredCategories(goal);
        Assert.Equal(decimal.Round(goal.PendingPlanningDays, 2), categories.Sum(item => item.Days));
        Assert.All(categories, item => Assert.True(item.Days > 0m));

        var collaborators = new[]
        {
            Employee(1, "Erick Escalante", 22m, VacationAlertRiskClass.Critico, "Tu situación vacacional"),
            Employee(2, "Juan Carlos Cárdenas", 16m, VacationAlertRiskClass.Alto),
            Employee(3, "Marcell Sánchez", 27m, VacationAlertRiskClass.Alto),
            Employee(4, "Marcia Albornoz", 30m, VacationAlertRiskClass.Alto)
        };
        var period = new DateOnly(2026, 12, 1);
        var reportDate = new DateOnly(2026, 12, 15);
        var planningDeadline = new DateOnly(2026, 12, 25);
        var registryDeadline = new DateOnly(2026, 12, 30);
        var (_, html) = VacationAlertEmailBuilder.Build(
            "Erick Escalante", period, reportDate, planningDeadline, registryDeadline,
            collaborators, [], 95m, 0m, 0m, 0m, 0m, false, null,
            portalUrl: "https://ibr.pe", managementGoal: goal,
            adaptationPeriodActive: true, adaptationPeriodEnd: new DateOnly(2027, 2, 28));

        var readableHtml = System.Net.WebUtility.HtmlDecode(html);
        Assert.Contains("¿Cuánto tengo gestionado actualmente?", readableHtml, StringComparison.Ordinal);
        Assert.Contains("No necesitas volver a planificar estos días.", readableHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Ya cubiertos", readableHtml, StringComparison.Ordinal);
        Assert.Contains($"{goal.PendingPlanningDays:0.##} días", readableHtml, StringComparison.Ordinal);
        var requiredStart = readableHtml.IndexOf("¿A quién debo planificar?", StringComparison.Ordinal);
        var adaptationStart = readableHtml.IndexOf("¿Puedo planificar después del vencimiento?", StringComparison.Ordinal);
        var deadlineStart = readableHtml.IndexOf("¿Hasta cuándo tengo plazo?", StringComparison.Ordinal);
        var quarterlyStart = readableHtml.IndexOf("¿Cómo va mi cumplimiento trimestral?", StringComparison.Ordinal);
        var otherStart = readableHtml.IndexOf("¿Qué otras situaciones debo revisar?", StringComparison.Ordinal);
        Assert.True(requiredStart >= 0 && requiredStart < adaptationStart && adaptationStart < deadlineStart
            && deadlineStart < quarterlyStart && quarterlyStart < otherStart);

        var requiredTable = readableHtml[requiredStart..adaptationStart];
        Assert.Contains("Erick Escalante", requiredTable, StringComparison.Ordinal);
        Assert.Contains("Juan Carlos Cárdenas", requiredTable, StringComparison.Ordinal);
        Assert.Contains("Marcell Sánchez", requiredTable, StringComparison.Ordinal);
        Assert.DoesNotContain("Marcia Albornoz", requiredTable, StringComparison.Ordinal);
        Assert.Contains("56 días", requiredTable, StringComparison.Ordinal);
        Assert.DoesNotContain("Prioriza:", readableHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("calculada por el motor", readableHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Marcia Albornoz", readableHtml, StringComparison.Ordinal);
        Assert.Contains("30 días", readableHtml, StringComparison.Ordinal);
        Assert.Contains("no amplía los plazos legales", readableHtml, StringComparison.Ordinal);
        Assert.Contains("Ir a planificación vacacional", readableHtml, StringComparison.Ordinal);
        Assert.Contains("Ibri · iBr EKOS", readableHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("19 días", readableHtml, StringComparison.Ordinal);
        Assert.Contains("Fecha programada", readableHtml, StringComparison.Ordinal);
        Assert.Contains("Generado", readableHtml, StringComparison.Ordinal);

        var report = new VacationAlertApproverReport(
            1, "Erick Escalante", "erick@ibr.com.pe", null, null, period, reportDate,
            planningDeadline, registryDeadline, 95m, 0m, 0m, 0m, 0m,
            collaborators, [], "[SIMULACIÓN] Vista previa", html)
        {
            ObjetivoGestion = goal,
            PeriodoAdaptacionActivo = true,
            FechaFinAdaptacion = new DateOnly(2027, 2, 28)
        };
        var logo = VacationAlertPdfBuilder.LoadLogo();
        var assistant = VacationAlertPdfBuilder.LoadAssistant();
        var pdf = VacationAlertPdfBuilder.Build(report, reportDate, logo, assistant);
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(pdf));
        var pdfText = System.Text.Encoding.Latin1.GetString(pdf);
        Assert.Contains("/Type /Page", pdfText, StringComparison.Ordinal);

        var previewDirectory = Path.Combine(FindProjectRoot(), "docs", "vacaciones", "vistas-previas-correo");
        Directory.CreateDirectory(previewDirectory);
        var previewHtml = VacationAlertEmailBuilder.AddTestBanner(html, "Vista previa local · sin envío")
            .Replace("cid:ibr-ekos-logo", "data:image/png;base64," + Convert.ToBase64String(logo), StringComparison.OrdinalIgnoreCase)
            .Replace("cid:ibri-assistant", "data:image/png;base64," + Convert.ToBase64String(assistant), StringComparison.OrdinalIgnoreCase);
        File.WriteAllText(Path.Combine(previewDirectory, "07_objetivo_gestion_erick.html"), previewHtml);
        File.WriteAllBytes(Path.Combine(previewDirectory, "07_objetivo_gestion_erick.pdf"), pdf);
    }

    private static VacationManagementGoalInput ErickInput()
    {
        var reportDate = new DateOnly(2026, 12, 15);
        var employees = Enumerable.Range(1, 15)
            .Select(id => new VacationManagementEligibleEmployee(id, 30m, true)).ToList();
        var needs = new[]
        {
            new VacationManagementPriorityNeed("erick", 1, "link-1", "2026-2027", new(2026, 12, 31), 22m, EmployeeName: "Erick Escalante"),
            new VacationManagementPriorityNeed("juan", 2, "link-2", "2026-2027", new(2027, 4, 13), 16m, EmployeeName: "Juan Carlos Cárdenas"),
            new VacationManagementPriorityNeed("marcell", 3, "link-3", "2026-2027", new(2027, 4, 28), 27m, EmployeeName: "Marcell Sánchez"),
            new VacationManagementPriorityNeed("marcia", 4, "link-4", "2026-2027", new(2027, 5, 1), 30m, EmployeeName: "Marcia Albornoz")
        };
        var coverage = new[]
        {
            new VacationManagementCoverage("erick-1", 1, new(2026, 12, 2), new(2026, 12, 2), 1m, 1m, VacationManagementCoverageStage.BukPending),
            new VacationManagementCoverage("erick-2", 1, new(2026, 12, 17), new(2026, 12, 17), 1m, 1m, VacationManagementCoverageStage.BukPending),
            new VacationManagementCoverage("juan-7", 2, new(2026, 12, 16), new(2026, 12, 22), 7m, 7m, VacationManagementCoverageStage.BukPending),
            new VacationManagementCoverage("other-gozed", 5, new(2026, 12, 14), new(2026, 12, 14), 1m, 1m, VacationManagementCoverageStage.Enjoyed),
            new VacationManagementCoverage("other-approved", 5, new(2026, 12, 15), new(2026, 12, 27), 13m, 13m, VacationManagementCoverageStage.Approved)
        };
        var allocations = new[]
        {
            new VacationManagementPriorityAllocation("erick", "erick-1", 1m),
            new VacationManagementPriorityAllocation("erick", "erick-2", 1m),
            new VacationManagementPriorityAllocation("juan", "juan-7", 7m)
        };
        return new VacationManagementGoalInput(reportDate, VacationManagementGoalWindow.RollingQuarter,
            new("preview-65", reportDate, 0.65m), employees, needs, coverage, allocations);
    }

    private static VacationAlertEmployeeReport Employee(int id, string name, decimal days, string priority,
        string section = "Tu equipo directo")
    {
        var risk = new VacationAlertEmployeeRisk(days, 0m, 0m, days, 0m, 0m, 0m, 0m,
            0m, days, priority, "FIFO", [], false);
        return new(id, name, $"user{id}@ibr.com.pe", null, null, risk) { Seccion = section };
    }

    private static string FindProjectRoot()
    {
        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ibr.Management.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? Directory.GetCurrentDirectory();
    }
}
