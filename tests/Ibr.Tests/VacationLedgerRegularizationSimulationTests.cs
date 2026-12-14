using Ibr.Application.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

public sealed class VacationLedgerRegularizationSimulationTests
{
    private const int EmployeeId = 6700;
    private const int RequestId = 15210;
    private const string Link = "BUK:6700:2020-01-01";

    [Fact]
    public void Sonia_simula_reduccion_de_derecho_y_reasignacion_sin_mutar_evidencia()
    {
        var (movements, assignments) = SoniaSnapshot();
        var target = SoniaTarget();

        var result = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, movements, assignments, [target.Right], [target.Request]);

        var previous = result.After.Single(row => row.Period == "2025-2026");
        var current = result.After.Single(row => row.Period == "2026-2027");
        Assert.True(result.Status == "Regularizable", string.Join(" | ", result.ReviewReasons));
        Assert.Equal(29.4167m, previous.Ganadas);
        Assert.Equal(29.4167m, previous.Tomadas);
        Assert.Equal(0m, previous.Saldo);
        Assert.Equal(2.5833m, current.Tomadas);
        Assert.Equal(25.75m, current.Truncas);
        Assert.Equal(23.1667m, current.Saldo);
        Assert.Equal(32m, result.After.Sum(row => row.Tomadas));
        Assert.Equal(23.1667m, result.After.Sum(row => row.Saldo));
        Assert.Equal(27m, target.Request.Assignments.Sum(item => item.Days));
        Assert.Equal(-0.5833m, Assert.Single(result.MovementProposals, item => item.Kind == "AjusteDerecho").Days);
        Assert.Equal(3, result.MovementProposals.Count);
        Assert.Equal(29.4167m, Assert.Single(result.ClosureProposals).EarnedDays);
        Assert.Equal(0m, Assert.Single(result.ClosureProposals).ClosingBalance);

        Assert.Equal(4, movements.Count);
        Assert.Equal(2, assignments.Count);
        Assert.Equal(30m, result.Before.Single(row => row.Period == "2025-2026").Ganadas);
        Assert.Equal(23.75m, result.Before.Single(row => row.Period == "2026-2027").Saldo);
    }

    [Theory]
    [InlineData("31", "1")]
    [InlineData("29.4167", "-0.5833")]
    public void Simula_incremento_y_reduccion_como_diferenciales_trazables(string targetText, string expectedDeltaText)
    {
        var targetDays = decimal.Parse(targetText, System.Globalization.CultureInfo.InvariantCulture);
        var expectedDelta = decimal.Parse(expectedDeltaText, System.Globalization.CultureInfo.InvariantCulture);
        var (movements, assignments) = SoniaSnapshot();
        var target = SoniaTarget() with { Right = SoniaTarget().Right with { EarnedDays = targetDays, ClosureId = null } };

        var result = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, movements, assignments, [target.Right], [target.Request]);

        var adjustment = Assert.Single(result.MovementProposals, item => item.Kind == "AjusteDerecho");
        Assert.Equal(expectedDelta, adjustment.Days);
        Assert.Equal(targetDays, result.After.Single(row => row.Period == "2025-2026").Ganadas);
    }

    [Fact]
    public void Insuficiencia_nueva_y_identidad_ambigua_quedan_pendientes_sin_plan_contable()
    {
        var (movements, assignments) = SoniaSnapshot();
        var target = SoniaTarget();
        var insufficient = target.Right with { EarnedDays = 20m, ClosureId = null };

        var deficit = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, movements, assignments, [insufficient], [target.Request]);
        var ambiguous = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, movements, assignments,
            [target.Right with { IdentityUnambiguous = false }], [target.Request]);
        var missingEvidence = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, movements, assignments,
            [target.Right with { HasDefinitiveEvidence = false }], [target.Request]);

        Assert.Equal("PendienteRevision", deficit.Status);
        Assert.Contains(deficit.ReviewReasons, reason => reason.Contains("saldo negativo nuevo", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("PendienteRevision", ambiguous.Status);
        Assert.Empty(ambiguous.MovementProposals);
        Assert.Equal("PendienteRevision", missingEvidence.Status);
        Assert.Empty(missingEvidence.MovementProposals);
    }

    [Fact]
    public void Caso_ya_correcto_no_propone_movimientos_y_la_clave_es_determinista()
    {
        var (movements, assignments) = SoniaSnapshot();
        var targets = SoniaTarget();
        var unchanged = targets with
        {
            Right = targets.Right with { EarnedDays = 30m, ClosureId = null },
            Request = targets.Request with
            {
                Assignments =
                [
                    new VacationRegularizationAssignmentTarget(VacationMovementBag.Legales, "2025-2026", 25m),
                    new VacationRegularizationAssignmentTarget(VacationMovementBag.Legales, "2026-2027", 2m),
                ]
            }
        };

        var first = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, movements, assignments, [unchanged.Right], [unchanged.Request]);
        var repeated = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, movements, assignments, [unchanged.Right], [unchanged.Request]);

        Assert.Equal("Correcto", first.Status);
        Assert.Empty(first.MovementProposals);
        Assert.Equal(first.SimulationKey, repeated.SimulationKey);
    }

    [Fact]
    public void Derecho_de_apertura_en_legales_vencidas_no_se_duplica_en_regularizacion()
    {
        var opening = Entry(90, VacationMovementType.Ajuste, VacationMovementBag.LegalesVencidas,
            "2023-2024", 30m, VacationMovementReference.Apertura,
            sourceRecordKey: VacationOpeningComponent.Derechos);
        var target = new VacationRegularizationRightTarget(
            "2023-2024", 30m, Link, "2023-2024", true, true);

        var result = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, [opening], [], [target], []);

        Assert.Equal("Correcto", result.Status);
        Assert.Empty(result.MovementProposals);
        Assert.Equal(30m, Assert.Single(result.Before).Ganadas);
        Assert.Equal(30m, Assert.Single(result.After).Ganadas);

        var increase = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, [opening], [], [target with { EarnedDays = 31m }], []);
        Assert.Equal("Regularizable", increase.Status);
        Assert.Equal(30m, increase.RecognizedRightsBefore["2023-2024"]);
        Assert.Equal(31m, increase.RecognizedRightsAfter["2023-2024"]);
        Assert.Equal(1m, Assert.Single(increase.MovementProposals).Days);
    }

    [Fact]
    public void Opening_y_ganadas_con_distinta_representacion_no_se_suman_dos_veces()
    {
        var expiredOpening = Entry(91, VacationMovementType.Ajuste, VacationMovementBag.LegalesVencidas,
            "2023-2024", 30m, VacationMovementReference.Apertura,
            sourceRecordKey: VacationOpeningComponent.Derechos);
        var ordinaryRight = Entry(92, VacationMovementType.Devengo, VacationMovementBag.Legales,
            "2023-2024", 30m);
        var target = new VacationRegularizationRightTarget(
            "2023-2024", 30m, Link, "2023-2024", true, true);

        var result = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, [expiredOpening, ordinaryRight], [], [target], []);

        Assert.Equal("Correcto", result.Status);
        Assert.Empty(result.MovementProposals);
        Assert.Equal(30m, VacationRightRecognition.SumRecognizedEarned(
            "2023-2024", result.Before, [expiredOpening, ordinaryRight]));

        var unlinked = expiredOpening with { Id = 93, VinculoLaboralId = null, EarningPeriodId = null };
        var needsReview = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, [unlinked], [], [target], []);
        Assert.Equal("PendienteRevision", needsReview.Status);
        Assert.Empty(needsReview.MovementProposals);
    }

    [Fact]
    public void Derecho_de_apertura_revertido_no_se_considera_vigente_ni_se_vuelve_a_agregar()
    {
        var original = Entry(94, VacationMovementType.Ajuste, VacationMovementBag.LegalesVencidas,
            "2023-2024", 30m, VacationMovementReference.Apertura,
            sourceRecordKey: VacationOpeningComponent.Derechos);
        var reversal = original with
        {
            Id = 95,
            Days = -30m,
            ReversalOfMovementId = original.Id,
            SourceRecordKey = "Regularizacion:ReversoDerecho",
        };
        var target = new VacationRegularizationRightTarget(
            "2023-2024", 0m, Link, "2023-2024", true, true);

        var result = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, [original, reversal], [], [target], []);

        Assert.Equal("Correcto", result.Status);
        Assert.Empty(result.MovementProposals);
        Assert.Equal(0m, result.RecognizedRightsBefore["2023-2024"]);
    }

    [Fact]
    public void Sonia_con_apertura_derechos_y_gocemacro_simula_delta_sin_asignaciones_inventadas()
    {
        var (movements, assignments) = SoniaSnapshot();
        var macroSnapshot = new List<VacationLedgerEntry>
        {
            movements[0] with
            {
                Type = VacationMovementType.Ajuste,
                ReferenceType = VacationMovementReference.Apertura,
                SourceRecordKey = VacationOpeningComponent.Derechos,
            },
            Entry(2, VacationMovementType.Ajuste, VacationMovementBag.Legales, "2025-2026", -30m,
                VacationMovementReference.Apertura, sourceRecordKey: VacationOpeningComponent.GoceMacro),
            Entry(3, VacationMovementType.Ajuste, VacationMovementBag.Legales, "2026-2027", -2m,
                VacationMovementReference.Apertura, sourceRecordKey: VacationOpeningComponent.GoceMacro),
            Entry(4, VacationMovementType.Truncas, VacationMovementBag.Truncas, "2026-2027", 25.75m),
        };
        var right = SoniaTarget().Right;
        var aggregate = new[]
        {
            new VacationRegularizationAggregateConsumptionTarget(
                RequestId, 27m, "2025-2026", 30m, 29.4167m, 24.4167m, 5m,
                Link, "2025-2026", true, true),
            new VacationRegularizationAggregateConsumptionTarget(
                RequestId, 27m, "2026-2027", 2m, 2.5833m, 2.5833m, 0m,
                Link, "2026-2027", true, true),
        };

        var result = VacationLedgerRegularizationSimulation.Simulate(
            EmployeeId, macroSnapshot, [], [right], [], aggregate);

        var previous = result.After.Single(row => row.Period == "2025-2026");
        var current = result.After.Single(row => row.Period == "2026-2027");
        Assert.Equal("Regularizable", result.Status);
        Assert.Equal(29.4167m, previous.Ganadas);
        Assert.Equal(29.4167m, previous.Tomadas);
        Assert.Equal(2.5833m, current.Tomadas);
        Assert.Equal(25.75m, current.Truncas);
        Assert.Equal(23.1667m, result.After.Sum(row => row.Saldo));
        Assert.Equal(27m, aggregate.Sum(item => item.VerifiedRequestDays));
        Assert.Contains(result.MovementProposals, item => item.Kind == "AjusteConsumoAgregado"
                                                          && item.Period == "2025-2026"
                                                          && item.Days == 0.5833m);
        Assert.Contains(result.MovementProposals, item => item.Kind == "AjusteConsumoAgregado"
                                                          && item.Period == "2026-2027"
                                                          && item.Days == -0.5833m);
        Assert.DoesNotContain(result.MovementProposals, item => item.Kind.Contains("GoceReasignado", StringComparison.Ordinal));
    }

    private static (IReadOnlyList<VacationLedgerEntry> Movements, IReadOnlyList<VacationMovementAllocation> Assignments)
        SoniaSnapshot() =>
    (
        [
            Entry(1, VacationMovementType.Devengo, VacationMovementBag.Legales, "2025-2026", 30m),
            Entry(2, VacationMovementType.Truncas, VacationMovementBag.Truncas, "2026-2027", 25.75m),
            Entry(3, VacationMovementType.Goce, VacationMovementBag.Legales, "2025-2026", -5m,
                referenceType: VacationMovementReference.Manual),
            Entry(4, VacationMovementType.Goce, null, null, -27m,
                referenceType: VacationMovementReference.Solicitud, referenceId: RequestId),
        ],
        [
            new VacationMovementAllocation(4, VacationMovementBag.Legales, "2025-2026", 25m),
            new VacationMovementAllocation(4, VacationMovementBag.Legales, "2026-2027", 2m),
        ]);

    private static (VacationRegularizationRightTarget Right, VacationRegularizationRequestTarget Request) SoniaTarget() =>
    (
        new VacationRegularizationRightTarget(
            "2025-2026", 29.4167m, Link, "2025-2026", true, true, ClosureId: 1001),
        new VacationRegularizationRequestTarget(
            RequestId, 4, 27m, Link, "2025-2026", true, true,
            [
                new VacationRegularizationAssignmentTarget(VacationMovementBag.Legales, "2025-2026", 24.4167m),
                new VacationRegularizationAssignmentTarget(VacationMovementBag.Legales, "2026-2027", 2.5833m),
            ]));

    private static VacationLedgerEntry Entry(
        int id,
        string type,
        string? bag,
        string? period,
        decimal days,
        string? referenceType = null,
        int? referenceId = null,
        string? sourceRecordKey = null) =>
        new(id, EmployeeId, type, bag, period, new DateOnly(2026, 12, 7), days,
            VinculoLaboralId: Link,
            EarningPeriodId: period,
            PostingKey: $"test:{id}",
            ReferenceType: referenceType,
            ReferenceId: referenceId,
            SourceRecordKey: sourceRecordKey);
}
