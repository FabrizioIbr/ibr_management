namespace Ibr.Application.Vacations.Planning;

public sealed record PlanningBlockInput(
    int Id,
    VacationBlockState State,
    int DaysCents,
    DateOnly StartDate,
    DateOnly EndDate,
    bool IncludesDecimal = false,
    int Order = 0);

public sealed record CoverageResult(
    int MetaCents,
    int FirmCents,
    int TentativeCents,
    int TotalCents,
    int RiskFirmCents,
    int FeasibilityGapCents);

public static class CoverageCalculator
{
    /// <summary>
    /// Firme = APPROVED + TAKEN. Tentativa = PLANNED + PENDING_APPROVAL.
    /// El riesgo visible usa cobertura firme; la factibilidad usa cobertura total.
    /// </summary>
    public static CoverageResult Calculate(int metaCents, IEnumerable<PlanningBlockInput> blocks)
    {
        var list = blocks.ToList();
        var firm = list.Where(block => VacationBlockStates.IsFirm(block.State)).Sum(block => block.DaysCents);
        var tentative = list.Where(block => VacationBlockStates.IsTentative(block.State)).Sum(block => block.DaysCents);
        var total = firm + tentative;
        return new CoverageResult(
            metaCents,
            firm,
            tentative,
            total,
            Math.Max(0, metaCents - firm),
            Math.Max(0, metaCents - total));
    }
}

/// <summary>Un bloque que excede el perfil se respeta; solo se exige ajuste al replanificar.</summary>
public sealed record ProfileViolation(
    int BlockId,
    int DaysCents,
    int MaxConsecutivos,
    bool ExceedsProfile,
    bool RequiresAdjustmentOnReplan);

public static class ProfileChecker
{
    public static IReadOnlyList<ProfileViolation> Check(
        IEnumerable<PlanningBlockInput> blocks,
        PlanningPolicy policy) =>
        blocks
            .Where(block => VacationBlockStates.IsLive(block.State))
            .Select(block =>
            {
                var days = PlanningCents.CeilDays(block.DaysCents);
                var exceeds = days > policy.MaxConsecutivos;
                return new ProfileViolation(block.Id, block.DaysCents, policy.MaxConsecutivos, exceeds, exceeds);
            })
            .ToList();
}

public sealed record FeasibilityResult(
    int WindowDays,
    int GapDays,
    int Blocks,
    int SeparationDays,
    int RequiredDays,
    int HolguraDays,
    bool Feasible);

public static class FeasibilityCalculator
{
    public static FeasibilityResult Calculate(
        DateOnly today,
        DateOnly maxGoceDate,
        int margenBukDias,
        int gapCents,
        int maxConsecutivos,
        int separacionMinimaDias)
    {
        var window = Math.Max(0, maxGoceDate.AddDays(-margenBukDias).DayNumber - today.DayNumber);
        var gapDays = PlanningCents.CeilDays(Math.Max(0, gapCents));
        if (gapDays == 0)
        {
            return new FeasibilityResult(window, 0, 0, separacionMinimaDias, 0, window, true);
        }

        var blocks = (int)Math.Ceiling(gapDays / (double)Math.Max(1, maxConsecutivos));
        var required = gapDays + Math.Max(0, blocks - 1) * Math.Max(0, separacionMinimaDias);
        var holgura = window - required;
        return new FeasibilityResult(window, gapDays, blocks, separacionMinimaDias, required, holgura, holgura >= 0);
    }
}

public sealed record ModeInput(
    int MonthsToMaxGoce,
    FeasibilityResult Feasibility,
    bool ProjectionExceedsCap,
    VacationMode? CurrentMode);

public static class ModeSelector
{
    /// <summary>
    /// Vencimiento: <= MesesVencimiento o holgura baja.
    /// Salvación: <= MesesSalvacion o holgura negativa.
    /// La histéresis solo aplica a la holgura; los meses son deterministas.
    /// </summary>
    public static VacationMode Select(ModeInput input, PlanningPolicy policy)
    {
        var holgura = input.Feasibility.HolguraDays;
        if (input.MonthsToMaxGoce <= policy.MesesSalvacion || holgura < 0)
        {
            return VacationMode.Salvacion;
        }

        if (input.MonthsToMaxGoce <= policy.MesesVencimiento)
        {
            return VacationMode.Vencimiento;
        }

        var holguraBaja = holgura <= policy.HolguraBajaDias;
        if (input.CurrentMode == VacationMode.Vencimiento)
        {
            return holgura > policy.HolguraBajaDias + policy.HolguraHisteresisDias
                ? VacationMode.Preventivo
                : VacationMode.Vencimiento;
        }

        if (holguraBaja) return VacationMode.Vencimiento;

        // El exceso de tope manda solo si no hay vencimiento cercano ni holgura baja.
        return input.ProjectionExceedsCap ? VacationMode.Exceso : VacationMode.Preventivo;
    }
}

/// <summary>Plazo del exceso de tope: mes en que la proyección de 2.5/mes superaría 30.</summary>
public static class ExcessDeadlineCalculator
{
    public static DateOnly Calculate(int balanceCents, DateOnly today, AccrualPolicy policy)
    {
        var cap = PlanningCents.FromDays(policy.CapPerPeriod);
        if (balanceCents >= cap) return today;

        var missing = cap - balanceCents;
        var monthsAtRisk = (int)Math.Ceiling(PlanningCents.ToDays(missing) / policy.DaysPerMonth);
        return today.AddMonths(Math.Max(0, monthsAtRisk));
    }
}

public sealed record EnvelopeInput(
    int EmployeeId,
    string EmployeeName,
    int MetaCents,
    IReadOnlyList<PlanningBlockInput> Blocks,
    DateOnly Today,
    DateOnly MaxGoceDate,
    int MonthsToMaxGoce,
    bool ProjectionExceedsCap,
    VacationMode? CurrentMode,
    PlanningPolicy Policy,
    int DecimalCents = 0,
    bool DecimalConsumed = false,
    int BalanceCents = 0,
    int UsableCents = 0,
    int VencidasCents = 0,
    ExpiredDaysPolicy ExpiredDaysPolicy = ExpiredDaysPolicy.Carry,
    int MaxChoiceDays = 5);

public sealed record EnvelopeBlock(
    int DaysCents,
    bool IncludesDecimal,
    bool Mandatory,
    string Label,
    DateOnly StartDate,
    DateOnly EndDate);

public sealed record PlanEnvelope(
    int EmployeeId,
    string EmployeeName,
    VacationMode? Mode,
    string Urgency,
    string Base,
    int MetaCents,
    int FirmCents,
    int TentativeCents,
    int RiskFirmCents,
    int GapCents,
    FeasibilityResult Feasibility,
    IReadOnlyList<EnvelopeBlock> Blocks,
    IReadOnlyList<ProfileViolation> ProfileViolations,
    IReadOnlyList<string> Reasons,
    string Source,
    DateOnly? ExcessDeadline = null,
    int UsableCents = 0,
    int ExcludedVencidasCents = 0,
    int ObligatoryCents = 0,
    int ChoiceCents = 0);

public static class EnvelopeCalculator
{
    public static PlanEnvelope Calculate(EnvelopeInput input)
    {
        var policy = input.Policy;
        var coverage = CoverageCalculator.Calculate(input.MetaCents, input.Blocks);
        var feasibility = FeasibilityCalculator.Calculate(
            input.Today,
            input.MaxGoceDate,
            policy.MargenBukDias,
            coverage.FeasibilityGapCents,
            policy.MaxConsecutivos,
            policy.SeparacionMinimaDias);
        var mode = ModeSelector.Select(
            new ModeInput(input.MonthsToMaxGoce, feasibility, input.ProjectionExceedsCap, input.CurrentMode),
            policy);
        var profile = ProfileChecker.Check(input.Blocks, policy);
        var urgency = input.MonthsToMaxGoce <= policy.MesesSalvacion ? "CRITICA"
            : input.MonthsToMaxGoce <= policy.MesesVencimiento ? "ALTA"
            : "DISPONIBLE";
        var baseType = coverage.MetaCents < policy.UmbralFlex * 100 ? "FLEX"
            : coverage.MetaCents < policy.UmbralLibre * 100 ? "FLEX_CONTROLADO"
            : "FRACCIONAMIENTO";

        var logicalSteps = ProposeBlocks(mode, baseType, coverage.FeasibilityGapCents, policy);
        var blocks = SplitAndDate(
            logicalSteps,
            input.DecimalConsumed ? 0 : input.DecimalCents,
            coverage.FeasibilityGapCents,
            input.Today,
            policy.MaxConsecutivos,
            policy.SeparacionMinimaDias);

        var excessDeadline = input.BalanceCents > 0 && mode == VacationMode.Exceso
            ? ExcessDeadlineCalculator.Calculate(input.BalanceCents, input.Today, new AccrualPolicy())
            : (DateOnly?)null;

        var usable = input.UsableCents > 0 ? input.UsableCents : coverage.MetaCents;
        var choiceBand = ChoiceBandCalculator.Calculate(
            new ChoiceBandInput(usable, coverage.FeasibilityGapCents, input.MaxChoiceDays));
        var excludedVencidas = input.ExpiredDaysPolicy == ExpiredDaysPolicy.Freeze
            ? Math.Max(0, input.VencidasCents)
            : 0;

        var reasons = new List<string>
        {
            $"Modo {mode} por meses={input.MonthsToMaxGoce} y holgura={feasibility.HolguraDays}.",
            $"Cobertura firme={PlanningCents.ToDays(coverage.FirmCents)}; tentativa={PlanningCents.ToDays(coverage.TentativeCents)}.",
            $"Ventana calendario={feasibility.WindowDays} (MargenBuk={policy.MargenBukDias}).",
            $"Requeridos={feasibility.RequiredDays} con MaxConsecutivos={policy.MaxConsecutivos} y separación={policy.SeparacionMinimaDias}.",
            $"Total motor={PlanningCents.ToDays(usable)}; vencidas excluidas={PlanningCents.ToDays(excludedVencidas)}; elección={PlanningCents.ToDays(choiceBand.ChoiceCents)}."
        };

        if (!feasibility.Feasible) reasons.Add("Factibilidad negativa: requiere Salvación o decisión humana.");
        if (profile.Any(violation => violation.ExceedsProfile)) reasons.Add("Hay bloques vigentes que exceden el perfil; se respetan hasta el replan.");
        if (excessDeadline is { } deadline) reasons.Add($"Plazo del exceso de tope: {deadline:yyyy-MM-dd}.");

        return new PlanEnvelope(
            input.EmployeeId,
            input.EmployeeName,
            mode,
            urgency,
            baseType,
            coverage.MetaCents,
            coverage.FirmCents,
            coverage.TentativeCents,
            coverage.RiskFirmCents,
            coverage.FeasibilityGapCents,
            feasibility,
            blocks,
            profile,
            reasons,
            "MPAV_PURE",
            excessDeadline,
            usable,
            excludedVencidas,
            choiceBand.ObligatoryCents,
            choiceBand.ChoiceCents);
    }

    private static List<(int Days, bool Mandatory)> ProposeBlocks(
        VacationMode mode,
        string baseType,
        int gapCents,
        PlanningPolicy policy)
    {
        if (gapCents <= 0) return [];

        if (mode is VacationMode.Salvacion or VacationMode.Exceso or VacationMode.Vencimiento
            || baseType == "FLEX")
        {
            return [(gapCents, false)];
        }

        if (baseType == "FLEX_CONTROLADO")
        {
            var first = Math.Min(policy.BloqueA * 100, gapCents);
            var steps = new List<(int, bool)> { (first, false) };
            if (gapCents > first) steps.Add((gapCents - first, false));
            return steps;
        }

        var a = Math.Min(policy.BloqueA * 100, gapCents);
        var second = Math.Max(0, Math.Min(policy.BloqueB * 100, gapCents - a));
        var rest = gapCents - a - second;
        var result = new List<(int, bool)> { (a, true) };
        if (second > 0) result.Add((second, true));
        if (rest > 0) result.Add((rest, false));
        return result;
    }

    /// <summary>
    /// Divide en bloques <= MaxConsecutivos, garantiza suma = D, incluye el decimal en el
    /// primer bloque y asigna fechas con separación >= S entre bloques. La suma y los
    /// límites se validan con excepción: el sobre nunca puede violar la factibilidad.
    /// </summary>
    private static IReadOnlyList<EnvelopeBlock> SplitAndDate(
        IReadOnlyList<(int Days, bool Mandatory)> steps,
        int decimalCents,
        int gapCents,
        DateOnly today,
        int maxConsecutivos,
        int separationDays)
    {
        if (gapCents <= 0) return [];

        var maxBlockCents = Math.Max(100, maxConsecutivos * 100);
        var chunks = new List<(int Days, bool Mandatory)>();

        // El decimal ya está dentro de D: se extrae de los pasos para no sumarlo dos veces.
        var adjusted = steps.ToList();
        var pendingDecimal = decimalCents;
        for (var i = 0; i < adjusted.Count && pendingDecimal > 0; i++)
        {
            var take = Math.Min(pendingDecimal, adjusted[i].Days);
            adjusted[i] = (adjusted[i].Days - take, adjusted[i].Mandatory);
            pendingDecimal -= take;
        }
        if (decimalCents > 0)
        {
            chunks.Add((decimalCents, true));
        }

        foreach (var step in adjusted)
        {
            var remaining = step.Days;
            while (remaining > 0)
            {
                var take = Math.Min(remaining, maxBlockCents);
                chunks.Add((take, step.Mandatory));
                remaining -= take;
            }
        }

        var total = chunks.Sum(chunk => chunk.Days);
        if (total != gapCents)
        {
            throw new InvalidOperationException($"MPAV invariant: bloques suman {total} y D es {gapCents}.");
        }

        var result = new List<EnvelopeBlock>(chunks.Count);
        var cursor = today;
        foreach (var chunk in chunks)
        {
            if (chunk.Days > maxBlockCents)
            {
                throw new InvalidOperationException($"MPAV invariant: bloque {chunk.Days} > MaxConsecutivos {maxBlockCents}.");
            }

            var end = cursor.AddDays(Math.Max(1, PlanningCents.CeilDays(chunk.Days)) - 1);
            result.Add(new EnvelopeBlock(
                chunk.Days,
                IncludesDecimal: false,
                chunk.Mandatory,
                "Planificado",
                cursor,
                end));
            cursor = end.AddDays(Math.Max(0, separationDays) + 1);
        }

        if (decimalCents > 0 && result.Count > 0)
        {
            result[0] = result[0] with { IncludesDecimal = true, Label = "Planificado + decimal" };
        }

        return result;
    }
}
