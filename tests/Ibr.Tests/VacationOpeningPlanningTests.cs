using Ibr.Application.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

public sealed class VacationOpeningPlanningTests
{
    [Fact]
    public void Distribuye_la_solicitud_34484_entre_los_periodos_que_atraviesa()
    {
        var assignments = VacationOpeningAssignmentDistributor.Distribute(
            employeeId: 14676,
            vacationId: 34484,
            start: new DateOnly(2026, 11, 11),
            end: new DateOnly(2026, 11, 16),
            days: 6m,
            hireDate: new DateOnly(2023, 11, 15),
            vinculoLaboralId: "BUK:14676:2023-11-15",
            bag: VacationMovementBag.Legales);

        Assert.Equal(2, assignments.Count);
        Assert.Equal(4m, assignments.Single(item => item.Period == "2025-2026").Days);
        Assert.Equal(2m, assignments.Single(item => item.Period == "2026-2027").Days);
        Assert.Equal(6m, assignments.Sum(item => item.Days));
        Assert.All(assignments, item => Assert.Equal(34484, item.VacationId));
    }

    [Fact]
    public void La_distribucion_por_fecha_usa_la_etiqueta_anual_del_resolutor()
    {
        var assignments = VacationOpeningAssignmentDistributor.Distribute(
            employeeId: 6887,
            vacationId: 33361,
            start: new DateOnly(2026, 11, 4),
            end: new DateOnly(2026, 11, 10),
            days: 7m,
            hireDate: new DateOnly(2020, 1, 1),
            vinculoLaboralId: "BUK:6887:2020-01-01",
            bag: VacationMovementBag.Legales);

        var assignment = Assert.Single(assignments);
        Assert.Equal("2026-2027", assignment.Period);
        Assert.Equal(7m, assignment.Days);
    }

    [Fact]
    public void La_distribucion_conserva_el_total_aunque_haya_redondeo()
    {
        var assignments = VacationOpeningAssignmentDistributor.Distribute(
            employeeId: 1,
            vacationId: 2,
            start: new DateOnly(2026, 11, 14),
            end: new DateOnly(2026, 11, 16),
            days: 1m,
            hireDate: new DateOnly(2020, 11, 15),
            vinculoLaboralId: "BUK:1:2020-11-15",
            bag: VacationMovementBag.Legales);

        Assert.Equal(1m, assignments.Sum(item => item.Days));
        Assert.All(assignments, item => Assert.True(item.Days > 0m));
    }

    [Fact]
    public void La_huella_del_contenido_es_estable_y_detecta_cambios()
    {
        var request = StagingRequest(derechos: 20m);

        var first = VacationOpeningLoteIdentity.ComputeContentHash(request);
        var second = VacationOpeningLoteIdentity.ComputeContentHash(StagingRequest(derechos: 20m));
        var changed = VacationOpeningLoteIdentity.ComputeContentHash(StagingRequest(derechos: 21m));

        Assert.Equal(64, first.Length);
        Assert.Equal(first, second);
        Assert.NotEqual(first, changed);
    }

    [Fact]
    public void El_alcance_vincula_corrida_corte_y_version_de_reglas()
    {
        var scope = VacationOpeningLoteIdentity.BuildScope(846, new DateOnly(2026, 11, 30));

        Assert.Contains("OpeningRun:846", scope);
        Assert.Contains("Cutoff:2026-11-30", scope);
        Assert.Contains(VacationOpeningRules.Version, scope);
    }

    [Fact]
    public void La_idempotencia_reutiliza_mismo_contenido_y_conflictua_con_otro()
    {
        var content = new string('A', 64);

        Assert.Equal(
            VacationOpeningLoteDecisionKind.Create,
            VacationOpeningLoteIdentity.Resolve(null, content, null).Kind);
        Assert.Equal(
            VacationOpeningLoteDecisionKind.Reuse,
            VacationOpeningLoteIdentity.Resolve(content, content, "Abierto").Kind);
        Assert.Equal(
            VacationOpeningLoteDecisionKind.ConflictContent,
            VacationOpeningLoteIdentity.Resolve(new string('B', 64), content, "Abierto").Kind);
        Assert.Equal(
            VacationOpeningLoteDecisionKind.ConflictNotOpen,
            VacationOpeningLoteIdentity.Resolve(content, content, "Promovido").Kind);
    }

    private static VacationOpeningStagingRequest StagingRequest(decimal derechos) =>
        new(
            OpeningRunId: 846,
            CutoffDate: new DateOnly(2026, 11, 30),
            Items:
            [
                new VacationOpeningCandidateResult(
                    EmployeeId: 14676,
                    VinculoLaboralId: "BUK:14676:2023-11-15",
                    Period: "2025-2026",
                    Bag: VacationMovementBag.Legales,
                    Confidence: VacationOpeningConfidence.Alta,
                    Status: "Aceptado",
                    Reason: null,
                    DerechosGenerados: derechos,
                    TruncasGeneradas: 0m,
                    GoceEfectivo: 4m,
                    Compensaciones: 0m,
                    ReservasAprobadas: 0m,
                    Neto: derechos - 4m,
                    Suspense: 0m,
                    BukBalance: null,
                    BukDifference: null,
                    PostingKey: "Opening:846:14676:2025-2026:Legales:14676:2025-2026",
                    SourceHash: new string('C', 64),
                    RequiresReview: false),
            ],
            Assignments:
            [
                new VacationOpeningStageAssignment(
                    14676, 34484, "BUK:14676:2023-11-15", "2025-2026",
                    VacationMovementBag.Legales, 4m),
            ]);
}
