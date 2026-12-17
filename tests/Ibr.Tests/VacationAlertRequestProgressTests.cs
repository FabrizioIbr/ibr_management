using Ibr.Application.Vacations.Alerts;
using Ibr.Infrastructure.Vacations;
using Ibr.Infrastructure.Vacations.Alerts;

namespace Ibr.Tests;

public sealed class VacationAlertRequestProgressTests
{
    private static readonly DateOnly AsOf = new(2026, 12, 17);

    [Fact]
    public void Classifies_approved_requests_using_effective_accounted_goce_and_shared_labels()
    {
        var full = Request(37584, AsOf, AsOf, 1m);
        VacationEffectiveAssignmentRow[] fullGoce = [Assignment(37584, 1m, AsOf)];
        var fullState = VacationAlertPresentation.ClassifyRequestProgress([full], fullGoce, AsOf);
        Assert.Equal(VacationAlertRequestProgress.FullyAccounted, fullState);
        Assert.Equal("Aprobada y gozada", VacationAlertPresentation.ActionStatusLabel(Label(fullState, 1m, 1m)));

        var partial = Request(37585, new(2026, 12, 16), new(2026, 12, 20), 5m);
        var partialState = VacationAlertPresentation.ClassifyRequestProgress(
            [partial], [Assignment(37585, 2m, AsOf)], AsOf);
        Assert.Equal(VacationAlertRequestProgress.PartiallyAccounted, partialState);
        Assert.Equal("Aprobada, goce parcial", VacationAlertPresentation.ActionStatusLabel(Label(partialState, 2m, 5m)));

        var future = Request(37586, new(2026, 12, 20), new(2026, 12, 21), 2m);
        Assert.Equal(VacationAlertRequestProgress.Future,
            VacationAlertPresentation.ClassifyRequestProgress([future], [], AsOf));

        var inProgress = Request(37587, new(2026, 12, 16), new(2026, 12, 18), 3m);
        Assert.Equal(VacationAlertRequestProgress.InProgress,
            VacationAlertPresentation.ClassifyRequestProgress([inProgress], [], AsOf));

        var elapsed = Request(37588, new(2026, 12, 10), new(2026, 12, 11), 2m);
        Assert.Equal(VacationAlertRequestProgress.AwaitingAccounting,
            VacationAlertPresentation.ClassifyRequestProgress([elapsed], [], AsOf));
        Assert.Equal("1 día", VacationAlertPresentation.DayCount(1m));
        Assert.Equal("2 días", VacationAlertPresentation.DayCount(2m));
    }

    [Fact]
    public void Html_and_pdf_render_the_same_effective_goce_classification()
    {
        var request = Request(37584, AsOf, AsOf, 1m);
        var progress = VacationAlertPresentation.ClassifyRequestProgress(
            [request], [Assignment(37584, 1m, AsOf)], AsOf);
        var action = new VacationAlertActionItem("Solicitud Buk", AsOf, AsOf, 1m, "approved",
            false, [], [37584])
        {
            ProgresoSolicitud = progress,
            DiasGoceEfectivo = 1m,
            DiasSolicitadosAprobados = 1m,
            DescansoCompletado = progress == VacationAlertRequestProgress.FullyAccounted
        };
        var risk = new VacationAlertEmployeeRisk(1m, 0m, 0m, 1m, 0m, 0m, 0m, 0m,
            0m, 1m, VacationAlertRiskClass.Critico, "FIFO", [], false);
        var employee = new VacationAlertEmployeeReport(6887, "Erick", "erick@ibr.pe", null, null, risk)
        {
            Seccion = "Tu equipo directo",
            Acciones = [action]
        };
        var period = new DateOnly(2026, 12, 1);
        var reportDate = AsOf;
        var planningDeadline = new DateOnly(2026, 12, 25);
        var registryDeadline = new DateOnly(2026, 12, 30);
        var (subject, html) = VacationAlertEmailBuilder.Build("Responsable", period, reportDate,
            planningDeadline, registryDeadline, [employee], [], 0m, 0m, 0m, 0m, 0m,
            false, null, portalUrl: "https://ibr.pe", includeActionDetails: true);
        Assert.Contains("Aprobada y gozada", System.Net.WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.DoesNotContain("Aprobada, fecha futura", System.Net.WebUtility.HtmlDecode(html), StringComparison.Ordinal);

        var report = new VacationAlertApproverReport(2, "Responsable", "responsable@ibr.pe", null, null,
            period, reportDate, planningDeadline, registryDeadline, 1m, 0m, 0m, 0m, 0m,
            [employee], [], subject, html);
        var pdf = VacationAlertPdfBuilder.Build(report, reportDate,
            VacationAlertPdfBuilder.LoadLogo(), VacationAlertPdfBuilder.LoadAssistant());
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(pdf));
        Assert.Equal("Aprobada y gozada", VacationAlertPresentation.ActionStatusLabel(action));
    }

    private static Ibr.Domain.Entities.VacationRequest Request(int id, DateOnly start, DateOnly end, decimal days) => new()
    {
        VacationId = id,
        EmployeeId = 6887,
        StartDate = start,
        EndDate = end,
        CalendarDays = days,
        Status = "approved"
    };

    private static VacationEffectiveAssignmentRow Assignment(int requestId, decimal days, DateOnly movementDate) =>
        new(requestId, 6887, requestId, requestId, "Legales", "2026-2027", days,
            "BUK:6887:2013-09-02", "2026-2027", true) { MovementDate = movementDate };

    private static VacationAlertActionItem Label(VacationAlertRequestProgress state, decimal effective, decimal requested) =>
        new("Solicitud Buk", AsOf, AsOf, requested, "approved", false, [], [])
        {
            ProgresoSolicitud = state,
            DiasGoceEfectivo = effective,
            DiasSolicitadosAprobados = requested
        };
}


