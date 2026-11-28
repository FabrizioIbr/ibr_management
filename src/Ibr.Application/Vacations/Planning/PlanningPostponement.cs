namespace Ibr.Application.Vacations.Planning;

/// <summary>
/// Proyección de un mes futuro. El saldo y el riesgo vienen del ledger/C4
/// proyectado; el motor no inventa devengos.
/// </summary>
public sealed record PostponementMonthInput(
    int Offset,
    DateOnly MonthStart,
    int UsableCents,
    int RiskCents);

public sealed record PostponementInput(
    int UsableNowCents,
    int RiskNowCents,
    DateOnly Today,
    DateOnly MaxGoceDate,
    int MinFirstBlockCents,
    int MaxConsecutivos,
    int SeparacionMinimaDias,
    int MargenBukDias,
    int MaxChoiceDays,
    IReadOnlyList<PostponementMonthInput> LaterMonths);

public sealed record PostponementMonthResult(
    int Offset,
    DateOnly MonthStart,
    int UsableCents,
    int RiskCents,
    int MandatoryCents,
    int ChoiceCents,
    int DelayCostCents,
    FeasibilityResult Feasibility,
    bool Viable,
    bool Impossible,
    string? Reason);

public sealed record PostponementResult(
    IReadOnlyList<PostponementMonthResult> Months,
    int RecommendedOffset,
    string Recommendation,
    bool PostponePossible,
    bool RequiresJustification,
    string? Warning);

/// <summary>
/// Simula "planificar ahora" contra "postergar a otro mes". El jefe conserva
/// la libertad de mover, pero el motor muestra el costo: más días obligatorios,
/// menos elección y, si no alcanza la ventana, inviabilidad.
/// </summary>
public static class PostponementCalculator
{
    public static PostponementResult Calculate(PostponementInput input)
    {
        var maxBlock = Math.Max(100, input.MaxConsecutivos * 100);
        var minFirst = Math.Max(0, input.MinFirstBlockCents);
        var now = Build(
            0,
            input.Today,
            input.UsableNowCents,
            input.RiskNowCents,
            0,
            input,
            minFirst,
            maxBlock);

        var months = new List<PostponementMonthResult> { now };
        foreach (var future in input.LaterMonths.OrderBy(month => month.Offset))
        {
            if (future.Offset <= 0) continue;
            months.Add(Build(
                future.Offset,
                future.MonthStart,
                future.UsableCents,
                future.RiskCents,
                now.MandatoryCents,
                input,
                minFirst,
                maxBlock));
        }

        var viable = months.Where(month => month.Viable).ToList();
        var recommended = viable.FirstOrDefault(month => month.Offset == 0)
            ?? viable.OrderBy(month => month.Offset).FirstOrDefault();
        var recommendedOffset = recommended?.Offset ?? 0;

        var later = months.Where(month => month.Offset > 0).ToList();
        var invalid = later.FirstOrDefault(month => month.Impossible);
        var delay = later
            .Where(month => month.Viable && month.DelayCostCents > 0)
            .OrderByDescending(month => month.DelayCostCents)
            .FirstOrDefault();

        var warningParts = new List<string>();
        if (invalid is not null)
        {
            warningParts.Add($"Postergar a {invalid.MonthStart:yyyy-MM} no es viable: {invalid.Reason}");
        }
        if (delay is not null)
        {
            warningParts.Add(
                $"El primer bloque obligatorio sube de {PlanningCents.ToDays(now.MandatoryCents)} a " +
                $"{PlanningCents.ToDays(delay.MandatoryCents)} días al postergar a {delay.MonthStart:yyyy-MM}.");
        }
        if (!now.Viable)
        {
            warningParts.Add("El escenario actual ya requiere Salvación o decisión humana.");
        }

        var recommendation = recommended is null
            ? "No hay escenario viable: requiere Salvación o decisión humana."
            : recommended.Offset == 0
                ? $"Planificar ahora: primer bloque {PlanningCents.ToDays(recommended.MandatoryCents)} días, " +
                  $"elección {PlanningCents.ToDays(recommended.ChoiceCents)} días."
                : $"No planificar ahora; primer mes viable: {recommended.MonthStart:yyyy-MM} con " +
                  $"{PlanningCents.ToDays(recommended.MandatoryCents)} días obligatorios.";

        return new PostponementResult(
            months,
            recommendedOffset,
            recommendation,
            PostponePossible: later.Any(month => month.Viable),
            RequiresJustification: later.Any(month => !month.Viable || month.DelayCostCents > 0),
            Warning: warningParts.Count == 0 ? null : string.Join(" ", warningParts));
    }

    private static PostponementMonthResult Build(
        int offset,
        DateOnly monthStart,
        int usableCents,
        int riskCents,
        int nowMandatoryCents,
        PostponementInput input,
        int minFirst,
        int maxBlock)
    {
        var usable = Math.Max(0, usableCents);
        var risk = Math.Max(0, riskCents);
        var mandatory = usable <= 0
            ? 0
            : Math.Min(usable, Math.Min(maxBlock, Math.Max(minFirst, risk)));
        var choice = Math.Min(
            Math.Max(0, input.MaxChoiceDays) * 100,
            Math.Max(0, usable - mandatory));
        var feasibility = FeasibilityCalculator.Calculate(
            monthStart,
            input.MaxGoceDate,
            input.MargenBukDias,
            risk,
            input.MaxConsecutivos,
            input.SeparacionMinimaDias);

        var reason = !feasibility.Feasible
            ? $"ventana {feasibility.WindowDays} días y requeridos {feasibility.RequiredDays}."
            : risk > usable
                ? "saldo insuficiente para cubrir el riesgo."
                : null;
        var impossible = reason is not null;

        return new PostponementMonthResult(
            offset,
            monthStart,
            usable,
            risk,
            mandatory,
            choice,
            mandatory - nowMandatoryCents,
            feasibility,
            Viable: !impossible,
            Impossible: impossible,
            Reason: reason);
    }
}
