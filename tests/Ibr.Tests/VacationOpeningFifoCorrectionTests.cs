using Ibr.Application.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

public sealed class VacationOpeningFifoCorrectionTests
{
    private static readonly DateOnly Cutoff = new(2026, 11, 30);

    [Fact]
    public void Jenni_6761_queda_1_acumulado_30_por_vencer_y_24_75_disponible()
    {
        var employee = Employee(6761, new DateOnly(2019, 2, 4));
        var items = new[]
        {
            Item(6761, "2024-2025", derechos: 30m, goceMacro: 26m, neto: 4m),
            Item(6761, "2025-2026", derechos: 30m, neto: 30m),
            Item(6761, "2026-2027", truncas: 24.75m, goceSolicitudes: 3m, neto: 21.75m),
        };
        var requests = new[]
        {
            Request(6761, 33690, new DateOnly(2026, 11, 6), 1m),
            Request(6761, 33691, new DateOnly(2026, 11, 10), 1m),
            Request(6761, 35109, new DateOnly(2026, 11, 18), 1m),
        };

        var result = VacationOpeningFifoCorrection.Apply(
            items, requests, [employee], new HashSet<(int, string)> { (6761, "2024-2025") }, Cutoff);
        var periods = result.Employees.Single().Periods;

        Assert.Equal(1m, periods.Single(period => period.Period == "2024-2025").AfterPending);
        Assert.Equal(1m, periods.Single(period => period.Period == "2024-2025").Acumuladas);
        Assert.True(periods.Single(period => period.Period == "2024-2025").AcVnProtected);
        Assert.Equal(30m, periods.Single(period => period.Period == "2025-2026").AfterPending);
        Assert.Equal(24.75m, periods.Single(period => period.Period == "2026-2027").AfterPending);
        Assert.Equal(55.75m, result.Employees.Single().AfterAvailable);
    }

    [Fact]
    public void Angel_7147_queda_1_vencido_30_por_vencer_y_25_disponible()
    {
        var employee = Employee(7147, new DateOnly(2021, 2, 1));
        var items = new[]
        {
            Item(7147, "2024-2025", derechos: 30m, goceMacro: 22m, neto: 8m),
            Item(7147, "2025-2026", derechos: 30m, neto: 30m),
            Item(7147, "2026-2027", truncas: 25m, goceSolicitudes: 7m, neto: 18m),
        };

        var result = VacationOpeningFifoCorrection.Apply(
            items, [Request(7147, 35340, new DateOnly(2026, 11, 23), 7m)],
            [employee], new HashSet<(int, string)>(), Cutoff);
        var periods = result.Employees.Single().Periods;

        Assert.Equal(1m, periods.Single(period => period.Period == "2024-2025").AfterPending);
        Assert.Equal(0m, periods.Single(period => period.Period == "2024-2025").Acumuladas);
        Assert.Equal(30m, periods.Single(period => period.Period == "2025-2026").AfterPending);
        Assert.Equal(25m, periods.Single(period => period.Period == "2026-2027").AfterPending);
    }

    [Fact]
    public void Erick_6887_queda_22_por_vencer_y_27_5_disponible()
    {
        var employee = Employee(6887, new DateOnly(2020, 1, 1));
        var items = new[]
        {
            Item(6887, "2025-2026", derechos: 30m, neto: 30m),
            Item(6887, "2026-2027", truncas: 27.5m, goceSolicitudes: 8m, neto: 19.5m),
        };
        var requests = new[]
        {
            Request(6887, 33360, new DateOnly(2026, 11, 2), 1m),
            Request(6887, 33361, new DateOnly(2026, 11, 4), 7m),
        };

        var result = VacationOpeningFifoCorrection.Apply(
            items, requests, [employee], new HashSet<(int, string)>(), Cutoff);
        var periods = result.Employees.Single().Periods;

        Assert.Equal(22m, periods.Single(period => period.Period == "2025-2026").AfterPending);
        Assert.Equal(27.5m, periods.Single(period => period.Period == "2026-2027").AfterPending);
    }

    [Fact]
    public void Luis_Minaya_16137_preserva_la_proteccion_ac_vn_sin_duplicar_derechos()
    {
        var employee = Employee(16137, new DateOnly(2024, 10, 4));
        var items = new[]
        {
            Item(16137, "2024-2025", derechos: 30m, goceMacro: 16m, neto: 14m),
            Item(16137, "2025-2026", derechos: 30m, compensaciones: 15m, neto: 15m),
            Item(16137, "2026-2027", truncas: 4.75m, neto: 4.75m),
        };

        var result = VacationOpeningFifoCorrection.Apply(
            items, [], [employee], new HashSet<(int, string)> { (16137, "2024-2025") }, Cutoff);
        var period = result.Employees.Single().Periods.Single(item => item.Period == "2024-2025");

        Assert.Equal(14m, period.AfterPending);
        Assert.Equal(14m, period.Acumuladas);
        Assert.True(period.AcVnProtected);
        Assert.Equal(33.75m, result.Employees.Single().AfterAvailable);
    }

    [Fact]
    public void Bianco_13664_imputa_15_dias_al_periodo_elegible_mas_antiguo()
    {
        var employee = Employee(13664, new DateOnly(2023, 1, 19));
        var items = new[]
        {
            Item(13664, "2025-2026", derechos: 30m, goceMacro: 13m, neto: 17m),
            Item(13664, "2026-2027", truncas: 25.92m, goceSolicitudes: 15m, neto: 10.92m),
        };
        var requests = new[]
        {
            Request(13664, 31776, new DateOnly(2026, 11, 10), 7m),
            Request(13664, 31875, new DateOnly(2026, 11, 18), 8m),
        };

        var result = VacationOpeningFifoCorrection.Apply(
            items, requests, [employee], new HashSet<(int, string)>(), Cutoff);
        var periods = result.Employees.Single().Periods;

        Assert.Equal(2m, periods.Single(period => period.Period == "2025-2026").AfterPending);
        Assert.Equal(25.92m, periods.Single(period => period.Period == "2026-2027").AfterPending);
        Assert.Equal(27.92m, result.Employees.Single().AfterAvailable);
    }

    [Fact]
    public void Baja_confianza_no_se_redistribuye_y_suspense_reservas_se_descuentan_una_vez()
    {
        var employee = Employee(9001, new DateOnly(2020, 1, 1), VacationOpeningConfidence.Baja);
        var items = new[]
        {
            Item(9001, "2025-2026", derechos: 30m, goceSolicitudes: 5m, neto: 25m, reservas: 2m),
            SuspenseItem(9001, 5m),
        };

        var result = VacationOpeningFifoCorrection.Apply(
            items, [Request(9001, 1, new DateOnly(2026, 10, 1), 5m)],
            [employee], new HashSet<(int, string)>(), Cutoff);
        var calculation = result.Employees.Single();

        Assert.True(calculation.AutomaticBlocked);
        Assert.Empty(calculation.Requests);
        Assert.Equal(25m, calculation.Periods.Single().AfterPending);
        Assert.Equal(5m, calculation.Suspense);
        Assert.Equal(18m, calculation.AfterAvailable);
    }

    [Fact]
    public void Deficit_se_conserva_sin_compensar_otra_bolsa()
    {
        var employee = Employee(9002, new DateOnly(2020, 1, 1));
        var items = new[]
        {
            Item(9002, "2025-2026", derechos: 10m, neto: 10m),
        };

        var result = VacationOpeningFifoCorrection.Apply(
            items, [Request(9002, 2, new DateOnly(2026, 10, 1), 15m)],
            [employee], new HashSet<(int, string)>(), Cutoff);
        var calculation = result.Employees.Single();

        Assert.Equal(0m, calculation.Periods.Single().AfterPending);
        Assert.Equal(5m, calculation.Unallocated);
        Assert.Equal(0m, calculation.AfterAvailable);
    }


    [Fact]
    public void El_builder_integra_ac_vn_y_asignaciones_corregidas_para_la_corrida_847()
    {
        var employee = Employee(6761, new DateOnly(2019, 2, 4));
        var items = new[]
        {
            Item(6761, "2024-2025", derechos: 30m, goceMacro: 26m, neto: 4m),
            Item(6761, "2025-2026", derechos: 30m, neto: 30m),
            Item(6761, "2026-2027", truncas: 24.75m, goceSolicitudes: 3m, neto: 21.75m),
        };
        var requests = new[]
        {
            Request(6761, 33690, new DateOnly(2026, 11, 6), 1m),
            Request(6761, 33691, new DateOnly(2026, 11, 10), 1m),
            Request(6761, 35109, new DateOnly(2026, 11, 18), 1m),
        };
        var correction = VacationOpeningFifoCorrection.Apply(
            items, requests, [employee], new HashSet<(int, string)> { (6761, "2024-2025") }, Cutoff);

        var scenario = VacationOpeningCorrectedScenarioBuilder.Build(correction, 847, []);

        var acVn = scenario.Items.Single(item => item.EmployeeId == 6761 && item.Period == "2024-2025");
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, acVn.LedgerType);
        Assert.Equal(VacationMovementBag.LegalesVencidas, acVn.Bag);
        Assert.Equal(1m, acVn.Acumuladas);
        Assert.Equal(1m, acVn.Neto);
        Assert.Equal(3m, scenario.Assignments.Where(item => item.EmployeeId == 6761).Sum(item => item.Days));
        Assert.All(scenario.Assignments.Where(item => item.EmployeeId == 6761), item =>
        {
            Assert.Equal("2024-2025", item.Period);
            Assert.Equal(VacationMovementBag.LegalesVencidas, item.Bag);
        });
    }

    [Fact]
    public void El_builder_conserva_asignaciones_originales_si_el_candidato_es_de_baja_confianza()
    {
        var employee = Employee(9001, new DateOnly(2020, 1, 1), VacationOpeningConfidence.Baja);
        var items = new[] { Item(9001, "2025-2026", derechos: 30m, goceSolicitudes: 5m, neto: 25m) };
        var request = Request(9001, 1, new DateOnly(2026, 10, 1), 5m);
        var original = new VacationOpeningStageAssignment(
            9001, 1, "BUK:9001:2000-01-01", "2025-2026", VacationMovementBag.Legales, 5m);
        var correction = VacationOpeningFifoCorrection.Apply(
            items, [request], [employee], new HashSet<(int, string)>(), Cutoff);

        var scenario = VacationOpeningCorrectedScenarioBuilder.Build(correction, 847, [original]);

        Assert.Contains(scenario.Assignments, item => item.VacationId == 1 && item.Days == 5m);
        Assert.True(scenario.Items.Single(item => item.Period == "2025-2026").RequiresReview);
        Assert.Equal("Revision", scenario.Items.Single(item => item.Period == "2025-2026").Status);
    }
    private static VacationOpeningEmployeeSource Employee(
        int employeeId,
        DateOnly hireDate,
        string confidence = VacationOpeningConfidence.Alta) =>
        new(employeeId, hireDate, null, confidence);

    private static VacationOpeningRequestEvidence Request(
        int employeeId,
        int vacationId,
        DateOnly start,
        decimal days) =>
        new(employeeId, vacationId, start, start.AddDays((int)days - 1), days, days, 0m, "test");

    private static VacationOpeningCandidateResult Item(
        int employeeId,
        string period,
        decimal derechos = 0m,
        decimal truncas = 0m,
        decimal goceMacro = 0m,
        decimal goceSolicitudes = 0m,
        decimal compensaciones = 0m,
        decimal reservas = 0m,
        decimal neto = 0m) =>
        new(
            EmployeeId: employeeId,
            VinculoLaboralId: $"BUK:{employeeId}:2000-01-01",
            Period: period,
            Bag: VacationMovementBag.Legales,
            Confidence: VacationOpeningConfidence.Alta,
            Status: "Aceptado",
            Reason: null,
            DerechosGenerados: derechos,
            TruncasGeneradas: truncas,
            GoceEfectivo: goceMacro + goceSolicitudes,
            Compensaciones: compensaciones,
            ReservasAprobadas: reservas,
            Neto: neto,
            Suspense: 0m,
            BukBalance: null,
            BukDifference: null,
            PostingKey: $"Opening:1:{employeeId}:{period}",
            SourceHash: new string('A', 64),
            RequiresReview: false,
            IsSuspense: false,
            GoceMacro: goceMacro,
            GoceSolicitudes: goceSolicitudes);

    private static VacationOpeningCandidateResult SuspenseItem(int employeeId, decimal days) =>
        new(
            EmployeeId: employeeId,
            VinculoLaboralId: $"BUK:{employeeId}:2000-01-01",
            Period: string.Empty,
            Bag: VacationMovementBag.Legales,
            Confidence: VacationOpeningConfidence.Alta,
            Status: "Aceptado",
            Reason: null,
            DerechosGenerados: 0m,
            TruncasGeneradas: 0m,
            GoceEfectivo: 0m,
            Compensaciones: 0m,
            ReservasAprobadas: 0m,
            Neto: 0m,
            Suspense: days,
            BukBalance: null,
            BukDifference: null,
            PostingKey: $"Opening:1:{employeeId}:suspense",
            SourceHash: new string('B', 64),
            RequiresReview: false,
            IsSuspense: true);
}
