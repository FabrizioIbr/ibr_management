using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

/// <summary>Reglas puras de la perspectiva de planificación.</summary>
public sealed class PlanningCoveragePolicyTests
{
    private static readonly DateOnly AsOf = new(2026, 11, 20);

    [Fact]
    public void Plan_local_sin_solicitud_es_cobertura_y_no_requiere_conciliacion()
    {
        var result = Build(
            target: 27m,
            plans: [Plan(1, "2026-12-03", "2026-12-10", 8m)],
            requests: []);

        Assert.Equal(8m, result.LocalUnconciliatedDays);
        Assert.Equal(0m, result.ConciliatedBukDays);
        Assert.Equal(8m, result.TotalPlanningCoverageDays);
        Assert.Equal(19m, result.PendingPlanningDays);
        Assert.Equal(0, result.PendingConciliations);
    }

    [Fact]
    public void Solicitud_parcial_excluida_no_reemplaza_el_plan_original()
    {
        var result = Build(
            target: 27m,
            plans: [Plan(1, "2026-12-03", "2026-12-10", 8m)],
            requests: [Request(100, "2026-12-04", "2026-12-07", 4m)]);

        Assert.Equal(8m, result.LocalUnconciliatedDays);
        Assert.Equal(0m, result.ConciliatedBukDays);
        Assert.Equal(8m, result.TotalPlanningCoverageDays);
        Assert.Equal(19m, result.PendingPlanningDays);
        Assert.Equal(1, result.PendingConciliations);
        Assert.Single(result.ExcludedRequests);
        Assert.Equal("Descuadre: existe un plan con fechas diferentes.", result.ExcludedRequests[0].Reason);
    }

    [Fact]
    public void Coincidencia_exacta_con_asociacion_formal_cuenta_una_sola_vez()
    {
        var result = Build(
            target: 27m,
            plans: [Plan(1, "2026-12-03", "2026-12-10", 8m, requestId: 101)],
            requests: [Request(101, "2026-12-03", "2026-12-10", 8m)]);

        Assert.Equal(0m, result.LocalUnconciliatedDays);
        Assert.Equal(8m, result.ConciliatedBukDays);
        Assert.Equal(8m, result.TotalPlanningCoverageDays);
        Assert.Equal(19m, result.PendingPlanningDays);
        Assert.Equal(0, result.PendingConciliations);
    }

    [Fact]
    public void Coincidencia_exacta_sin_SolicitudId_no_es_conciliacion_formal()
    {
        var result = Build(
            target: 27m,
            plans: [Plan(1, "2026-12-03", "2026-12-10", 8m)],
            requests: [Request(101, "2026-12-03", "2026-12-10", 8m)]);

        Assert.Equal(8m, result.LocalUnconciliatedDays);
        Assert.Equal(0m, result.ConciliatedBukDays);
        Assert.Equal(8m, result.TotalPlanningCoverageDays);
        Assert.Equal(1, result.PendingConciliations);
    }

    [Fact]
    public void Espejo_de_buk_sin_incorporacion_no_aporta_cobertura()
    {
        var result = Build(
            target: 27m,
            plans: [Plan(1, "2026-12-04", "2026-12-07", 4m, origin: VacationPlanOrigin.BukEspejo, requestId: 102)],
            requests: [Request(102, "2026-12-04", "2026-12-07", 4m)]);

        Assert.Equal(0m, result.TotalPlanningCoverageDays);
        Assert.Equal(27m, result.PendingPlanningDays);
        Assert.Equal(1, result.PendingConciliations);
    }

    [Fact]
    public void Solicitud_sin_planificacion_no_aporta_cobertura()
    {
        var result = Build(
            target: 27m,
            plans: [],
            requests: [Request(103, "2026-12-04", "2026-12-07", 4m)]);

        Assert.Equal(0m, result.TotalPlanningCoverageDays);
        Assert.Equal(27m, result.PendingPlanningDays);
        Assert.Equal(1, result.PendingConciliations);
        Assert.Contains(result.ExcludedRequests, item => item.Request.VacationId == 103);
    }

        [Fact]
    public void Approved_historicas_antes_del_corte_se_regularizan()
    {
        var result = Build(
            27m,
            [],
            [Request(201, "2025-05-01", "2025-05-10", 10m, status: "approved"),
             Request(202, "2026-01-02", "2026-01-08", 7m, status: "approved")],
            cutoff: new DateOnly(2026, 11, 30));

        Assert.Equal(2, result.HistoricalRequests.Count);
        Assert.All(result.ExcludedRequests, item =>
        {
            Assert.True(item.IsHistoricalRegularized);
            Assert.False(item.RequiresReview);
        });
        Assert.Equal(0, result.PendingConciliations);
        Assert.Empty(result.PendingRequestIds);
    }

    [Fact]
    public void Approved_futura_sigue_requiriendo_conciliacion()
    {
        var result = Build(
            27m,
            [],
            [Request(203, "2026-12-01", "2026-12-05", 5m, status: "approved")],
            cutoff: new DateOnly(2026, 11, 30));

        Assert.Empty(result.HistoricalRequests);
        Assert.Equal(1, result.PendingConciliations);
        Assert.Contains(result.ExcludedRequests, item => item.Request.VacationId == 203 && item.RequiresReview);
    }

    [Fact]
    public void Submitted_anterior_al_corte_no_se_regulariza()
    {
        var result = Build(
            27m,
            [],
            [Request(204, "2025-05-01", "2025-05-10", 10m, status: "submitted")],
            cutoff: new DateOnly(2026, 11, 30));

        Assert.Empty(result.HistoricalRequests);
        Assert.Equal(1, result.PendingConciliations);
    }

    [Fact]
    public void Approved_posterior_al_corte_ya_finalizada_no_se_regulariza()
    {
        var result = Build(
            27m,
            [],
            [Request(205, "2026-12-01", "2026-12-05", 5m, status: "approved")],
            cutoff: new DateOnly(2026, 11, 30));

        Assert.Empty(result.HistoricalRequests);
        Assert.Equal(1, result.PendingConciliations);
    }

    [Fact]
    public void Historica_con_auditoria_conserva_revision()
    {
        var result = Build(
            27m,
            [],
            [Request(206, "2025-05-01", "2025-05-10", 10m, status: "approved", requiresAudit: true)],
            cutoff: new DateOnly(2026, 11, 30));

        Assert.Empty(result.HistoricalRequests);
    }

    [Fact]
    public void Historica_con_conciliacion_valida_conserva_trazabilidad()
    {
        var result = Build(
            27m,
            [Plan(1, "2025-05-01", "2025-05-10", 10m, requestId: 207)],
            [Request(207, "2025-05-01", "2025-05-10", 10m, status: "approved")],
            cutoff: new DateOnly(2026, 11, 30));

        Assert.Empty(result.HistoricalRequests);
        Assert.Single(result.ConciliatedPlans);
        // La evidencia histórica se conserva, pero no genera cobertura futura.
        Assert.Equal(0m, result.ConciliatedBukDays);
    }

    [Fact]
    public void Solicitud_pasada_pendiente_conciliada_cuenta_la_cobertura_no_descontada()
    {
        var asOf = new DateOnly(2026, 12, 11);
        var result = PlanningCoverageBuilder.Build(new PlanningCoverageInput(
            10, asOf, 22m,
            [
                Plan(1, "2026-12-02", "2026-12-02", 1m, requestId: 101, origin: VacationPlanOrigin.BukIncorporado),
                Plan(2, "2026-12-17", "2026-12-17", 1m, requestId: 102, origin: VacationPlanOrigin.BukIncorporado)
            ],
            [
                Request(101, "2026-12-02", "2026-12-02", 1m, status: "submitted"),
                Request(102, "2026-12-17", "2026-12-17", 1m, status: "submitted")
            ]));

        Assert.Equal(2m, result.ConciliatedBukDays);
        Assert.Equal(2m, result.TotalPlanningCoverageDays);
        Assert.Equal(20m, result.PendingPlanningDays);
        Assert.Equal(0, result.PendingConciliations);
    }

    [Fact]
    public void Solicitud_pasada_aprobada_ya_descontada_no_se_recuenta()
    {
        var asOf = new DateOnly(2026, 12, 11);
        var result = PlanningCoverageBuilder.Build(new PlanningCoverageInput(
            10, asOf, 22m,
            [
                Plan(1, "2026-12-02", "2026-12-02", 1m, requestId: 101, origin: VacationPlanOrigin.BukIncorporado),
                Plan(2, "2026-12-17", "2026-12-17", 1m, requestId: 102, origin: VacationPlanOrigin.BukIncorporado)
            ],
            [
                Request(101, "2026-12-02", "2026-12-02", 1m, status: "approved"),
                Request(102, "2026-12-17", "2026-12-17", 1m, status: "submitted")
            ]));

        Assert.Equal(1m, result.ConciliatedBukDays);
        Assert.Equal(1m, result.TotalPlanningCoverageDays);
        Assert.Equal(21m, result.PendingPlanningDays);
    }

    [Fact]
    public void Historica_con_plan_original_en_descuadre_no_se_oculta()
    {
        var result = Build(
            27m,
            [Plan(1, "2025-05-02", "2025-05-10", 9m)],
            [Request(208, "2025-05-01", "2025-05-10", 10m, status: "approved")],
            cutoff: new DateOnly(2026, 11, 30));

        Assert.Empty(result.HistoricalRequests);
        Assert.Equal(1, result.PendingConciliations);
        Assert.Contains(result.ExcludedRequests, item => item.Request.VacationId == 208 && item.RequiresReview);
    }

private static PlanningCoverageResult Build(
        decimal target,
        IReadOnlyList<PlanningCoveragePlanInput> plans,
        IReadOnlyList<PlanningCoverageRequestInput> requests,
        DateOnly? cutoff = null) =>
        PlanningCoverageBuilder.Build(new PlanningCoverageInput(
            10, AsOf, target, plans, requests, HistoricalRegularizationStart: cutoff));

    private static PlanningCoveragePlanInput Plan(
        int id,
        string start,
        string end,
        decimal days,
        int? requestId = null,
        string origin = VacationPlanOrigin.Aprobador) =>
        new(id, 10, null, DateOnly.Parse(start), DateOnly.Parse(end), days, origin, "Pendiente", requestId, null);

    private static PlanningCoverageRequestInput Request(
        int id,
        string start,
        string end,
        decimal days,
        string status = "submitted",
        bool requiresAudit = false) =>
        new(id, 10, DateOnly.Parse(start), DateOnly.Parse(end), days, status, requiresAudit);
}
