using Ibr.Application.Vacations;

namespace Ibr.Tests;

public sealed class VacationConfidenceReevaluationTests
{
    private static readonly DateOnly Cutoff = new(2026, 12, 8);
    private const string Vinculo = "BUK";

    // Ganadas C3, Truncas C3 (evidencia de producción entregada en 6.S.9.3).
    private static readonly Dictionary<int, (decimal Ganadas, decimal Truncas)> C3 = new()
    {
        [6977] = (30.0000m, 2.1700m), [14579] = (29.8333m, 15.9200m), [15387] = (30.0000m, 2.2500m),
        [16438] = (29.8333m, 27.5000m), [16771] = (30.0000m, 10.1700m), [16884] = (30.0000m, 19.0000m),
        [16902] = (29.7500m, 7.9200m), [17052] = (28.5000m, 16.2500m), [17074] = (30.0000m, 15.8300m),
        [17109] = (29.9167m, 3.1700m), [17173] = (30.0000m, 13.7500m), [17175] = (30.0000m, 13.5000m),
        [17245] = (29.5833m, 0.6700m), [17302] = (30.0000m, 12.0800m), [17344] = (22.3333m, 0.6700m),
        [17351] = (29.9167m, 11.2500m), [17489] = (30.0000m, 8.1700m), [17500] = (29.5000m, 7.7500m),
        [17559] = (30.0000m, 6.2500m), [17590] = (30.0000m, 5.1700m), [17612] = (29.9167m, 5.0000m),
        [17616] = (29.8333m, 5.0000m), [17678] = (30.0000m, 3.7500m), [17685] = (30.0000m, 3.3300m),
        [17708] = (30.0000m, 2.6700m), [17710] = (30.0000m, 2.4200m), [17715] = (29.9167m, 2.3300m),
        [17760] = (29.9167m, 1.6700m), [17762] = (30.0000m, 1.6700m),
    };

    private static readonly Dictionary<int, List<VacationConfidenceReevaluation.RequestEvidence>> Requests = new()
    {
        [16902] = [Req(32733, "2026-11-02", "2026-11-30", 29m, attributed: 0m)],
        [17109] = [Req(37551, "2026-12-04", "2026-12-06", 3m)],
        [17245] = [Req(34779, "2026-11-17", "2026-11-22", 6m)],
        [17302] = [Req(36367, "2026-11-19", "2026-11-24", 6m)],
        [17559] = [Req(37254, "2026-12-28", "2027-01-03", 7m, attributed: 0m)],
        [17678] = [Req(34647, "2026-11-16", "2026-11-16", 1m), Req(34648, "2026-11-20", "2026-11-25", 6m)],
        [17685] = [Req(33789, "2026-11-09", "2026-11-09", 1m)],
        [17715] = [Req(36529, "2026-12-07", "2026-12-14", 8m, attributed: 0m)],
        [17760] = [Req(36531, "2026-11-27", "2026-11-29", 3m)],
        [17762] = [Req(36958, "2026-12-26", "2027-01-03", 9m, attributed: 0m)],
    };

    [Fact]
    public void DryRun_reevalua_los_29_y_concilia_los_casos_de_aceptacion()
    {
        var results = VacationConfidenceReevaluation.DryRun(BuildInputs());
        var byId = results.ToDictionary(result => result.EmployeeId);

        Assert.Equal(29, results.Count);
        Assert.Equal(8.6700m, byId[16902].SaldoFuncional);
        Assert.Equal(0.7500m, byId[16902].DerechoPendiente);
        Assert.Equal(7.9200m, byId[16902].TruncasC3);
        Assert.Equal(VacationConfidenceReevaluation.Media, byId[16902].ProposedConfidence);

        Assert.Equal(26.7500m, byId[17678].SaldoFuncional);
        Assert.Equal(28.5867m, byId[17760].SaldoFuncional);
        Assert.Equal(24.2533m, byId[17245].SaldoFuncional);
        Assert.Equal(23.0033m, byId[17344].SaldoFuncional);

        Assert.Equal(227.2800m, results.Sum(result => result.TruncasC3));
        Assert.Equal(24, results.Count(result => result.ProposedConfidence == VacationConfidenceReevaluation.Alta));
        Assert.Equal(5, results.Count(result => result.ProposedConfidence == VacationConfidenceReevaluation.Media));
        Assert.Equal(0, results.Count(result => result.ProposedConfidence == VacationConfidenceReevaluation.Baja));
    }

    [Fact]
    public void Ausencia_de_IND_no_degrada_a_Baja_si_C3_sustenta_y_atribuye()
    {
        var input = new VacationConfidenceReevaluation.Input(
            9001, Cutoff, Vinculo, "2025-2026", 30m, 2m, 0m, 30m, HasC3: true,
            Requests: [Req(1, "2026-11-01", "2026-11-05", 5m)]);
        var result = VacationConfidenceReevaluation.Evaluate(input);
        Assert.Equal(VacationConfidenceReevaluation.Alta, result.ProposedConfidence);
    }

    [Fact]
    public void Sin_C3_conserva_Baja()
    {
        var input = new VacationConfidenceReevaluation.Input(
            17093, Cutoff, Vinculo, "2026-2027", null, null, null, null, HasC3: false, Requests: []);
        Assert.Equal(VacationConfidenceReevaluation.Baja,
            VacationConfidenceReevaluation.Evaluate(input).ProposedConfidence);
    }

    [Fact]
    public void Solicitud_sin_atribucion_degrada_a_Media_no_a_Baja()
    {
        var input = new VacationConfidenceReevaluation.Input(
            9002, Cutoff, Vinculo, "2025-2026", 30m, 2m, 0m, 30m, HasC3: true,
            Requests: [Req(2, "2026-11-01", "2026-11-05", 5m, attributed: 0m)]);
        var result = VacationConfidenceReevaluation.Evaluate(input);
        Assert.Equal(VacationConfidenceReevaluation.Media, result.ProposedConfidence);
        Assert.Contains(2, result.RequestsWithoutAttribution);
    }

    [Fact]
    public void Adelanto_y_reservas_futuras_quedan_en_Media()
    {
        var adelanto = VacationConfidenceReevaluation.Evaluate(new VacationConfidenceReevaluation.Input(
            9003, Cutoff, Vinculo, "2025-2026", 30m, 0.67m, 0m, 30m, HasC3: true,
            Requests: [Req(3, "2026-11-17", "2026-11-22", 6m)], AdelantoPending: true));
        Assert.Equal(VacationConfidenceReevaluation.Media, adelanto.ProposedConfidence);

        var futura = VacationConfidenceReevaluation.Evaluate(new VacationConfidenceReevaluation.Input(
            9004, Cutoff, Vinculo, "2025-2026", 30m, 2m, 0m, 30m, HasC3: true,
            Requests: [Req(4, "2026-12-28", "2027-01-03", 7m, attributed: 0m)]));
        Assert.Equal(VacationConfidenceReevaluation.Media, futura.ProposedConfidence);
    }

    [Fact]
    public void Discrepancia_real_de_derechos_conserva_Baja()
    {
        var input = new VacationConfidenceReevaluation.Input(
            9005, Cutoff, Vinculo, "2025-2026", 29.75m, 7.92m, 0m, 25m, HasC3: true, Requests: []);
        Assert.Equal(VacationConfidenceReevaluation.Baja,
            VacationConfidenceReevaluation.Evaluate(input).ProposedConfidence);
    }

    private static IEnumerable<VacationConfidenceReevaluation.Input> BuildInputs()
    {
        foreach (var (employeeId, (ganadas, truncas)) in C3)
        {
            var requests = Requests.GetValueOrDefault(employeeId) ?? [];
            yield return new VacationConfidenceReevaluation.Input(
                employeeId, Cutoff, Vinculo, "2025-2026", ganadas, truncas,
                RecognizedTruncasMovements: 0m,
                GanadasC4: ganadas,
                HasC3: true,
                Requests: requests,
                AttributionPending: employeeId == 16902,
                AdelantoPending: employeeId == 17245,
                OriginalConfidence: VacationConfidenceReevaluation.Baja);
        }
    }

    private static VacationConfidenceReevaluation.RequestEvidence Req(
        int id, string start, string end, decimal days, decimal? attributed = null) =>
        new(id, DateOnly.Parse(start), DateOnly.Parse(end), days, attributed ?? days, "approved");
}
