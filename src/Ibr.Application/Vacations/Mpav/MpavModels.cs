namespace Ibr.Application.Vacations.Mpav;

/// <summary>Estados explícitos de un bloque MPAV.</summary>
public static class MpavBlockState
{
    public const string Planned = "PLANNED";
    public const string PendingApproval = "PENDING_APPROVAL";
    public const string Approved = "APPROVED";
    public const string Taken = "TAKEN";
    public const string Cancelled = "CANCELLED";

    public static bool IsLive(string state) => state is Planned or PendingApproval or Approved or Taken;
}

public static class MpavPlanMode
{
    public const string TodoDeUna = "TODO_DE_UNA";
    public const string Progresivo = "PROGRESIVO";
    public const string Soft = "SOFT";
    public const string Flex = "FLEX";
    public const string Fraccionamiento = "FRACCIONAMIENTO";
    public const string Bloqueado = "BLOQUEADO";
}

public static class MpavUrgency
{
    public const string Critica = "CRITICA";
    public const string Alta = "ALTA";
    public const string Media = "MEDIA";
    public const string Baja = "BAJA";
}

public static class MpavBase
{
    public const string Flex = "FLEX";
    public const string FlexControlado = "FLEX_CONTROLADO";
    public const string Fraccionamiento = "FRACCIONAMIENTO";
}

/// <summary>Días y reglas en centésimas enteras (1 día = 100). Nunca float.</summary>
public static class MpavCents
{
    public static int FromDays(decimal days) =>
        checked((int)decimal.Round(days * 100m, 0, MidpointRounding.AwayFromZero));

    public static decimal ToDays(int cents) => cents / 100m;

    public static int Fraction(int totalCents) => ((totalCents % 100) + 100) % 100;

    public static int FloorDaysCents(int cents) => cents - Fraction(cents);
}

/// <summary>Parámetros configurables (se persisten en MPAV_Config).</summary>
public sealed record MpavParameters(
    int BloqueA = 7,
    int BloqueB = 8,
    int UmbralLibre = 15,
    int UmbralFlex = 10,
    int MesesUrgAlta = 3,
    int MesesUrgMedia = 6,
    int MaxAdelanto = 0,
    bool PermiteAdelanto = true,
    bool PermiteCancelarObligatorio = false,
    bool PermiteCancelarAprobado = true)
{
    public static MpavParameters Default { get; } = new();
}

public sealed record MpavPlanInput(
    int TotalCents,
    int UsedCents,
    int ReservedCents,
    int AccruedTodayCents,
    int MonthsToMaxGoce,
    bool DecimalConsumed,
    MpavParameters Parameters);

public sealed record MpavPlanStep(int DaysCents, bool IncludesDecimal, bool Mandatory);

public sealed record MpavPlanResult(
    IReadOnlyList<MpavPlanStep> Steps,
    string Mode,
    string Urgency,
    string Base,
    int AdvanceCents,
    int DecimalCents,
    string? BlockedReason)
{
    public bool IsBlocked => BlockedReason is not null;
}

/// <summary>Planificador adaptativo puro (sin BD). La UI solo debe renderizar su resultado.</summary>
public static class MpavPlanner
{
    public static MpavPlanResult Plan(MpavPlanInput input)
    {
        var p = input.Parameters;
        var total = Math.Max(0, input.TotalCents);
        var used = Math.Max(0, input.UsedCents);
        var reserved = Math.Max(0, input.ReservedCents);
        var d = Math.Max(0, total - used - reserved);
        var r = MpavCents.Fraction(total);
        var advance = Math.Max(0, used + reserved - input.AccruedTodayCents);

        var urgency = input.MonthsToMaxGoce <= 1 ? MpavUrgency.Critica
            : input.MonthsToMaxGoce <= p.MesesUrgAlta ? MpavUrgency.Alta
            : input.MonthsToMaxGoce <= p.MesesUrgMedia ? MpavUrgency.Media
            : MpavUrgency.Baja;

        var baseType = d < p.UmbralFlex * 100 ? MpavBase.Flex
            : d < p.UmbralLibre * 100 ? MpavBase.FlexControlado
            : MpavBase.Fraccionamiento;

        if (d <= 0)
        {
            return new MpavPlanResult([], MpavPlanMode.Flex, urgency, baseType, advance, r, null);
        }

        // Ajuste por adelanto: no se puede empeorar A y no se puede planificar más de lo devengado.
        if (advance > 0)
        {
            if (!p.PermiteAdelanto && advance > p.MaxAdelanto * 100)
            {
                return new MpavPlanResult([], MpavPlanMode.Bloqueado, urgency, baseType, advance, r, "ADELANTO_NO_PERMITIDO");
            }

            var maxNueva = Math.Max(0, input.AccruedTodayCents - used - reserved);
            if (maxNueva < 100 && d > r)
            {
                return new MpavPlanResult([], MpavPlanMode.Bloqueado, urgency, baseType, advance, r, "BLOQUEADO_POR_ADELANTO");
            }
        }

        var baseCents = input.DecimalConsumed ? d : d - r;
        var (mode, rawSteps) = BuildSteps(baseCents, input.MonthsToMaxGoce, urgency, baseType, p);

        var steps = rawSteps
            .Where(cents => cents > 0)
            .Select((cents, index) => new MpavPlanStep(cents, false, IsMandatory(mode, index)))
            .ToList();

        // Regla dura 1: el decimal va en el PRIMER bloque, nunca en el último.
        if (r > 0 && !input.DecimalConsumed && steps.Count > 0)
        {
            steps[0] = steps[0] with { DaysCents = steps[0].DaysCents + r, IncludesDecimal = true };
        }

        // Ajuste por adelanto sobre el primer bloque.
        if (advance > 0)
        {
            var maxNueva = Math.Max(0, input.AccruedTodayCents - used - reserved);
            if (maxNueva > 0 && steps.Count > 0 && steps[0].DaysCents > maxNueva)
            {
                var excess = steps[0].DaysCents - maxNueva;
                if (steps[0].IncludesDecimal && maxNueva < r)
                {
                    return new MpavPlanResult([], MpavPlanMode.Bloqueado, urgency, baseType, advance, r, "BLOQUEADO_POR_ADELANTO");
                }

                steps[0] = steps[0] with { DaysCents = maxNueva };
                if (steps.Count > 1)
                {
                    steps[1] = steps[1] with { DaysCents = steps[1].DaysCents + excess };
                }
                else
                {
                    steps.Add(new MpavPlanStep(excess, false, false));
                }
            }
        }

        return new MpavPlanResult(steps, mode, urgency, baseType, advance, r, null);
    }

    private static (string Mode, List<int> Steps) BuildSteps(
        int d, int months, string urgency, string baseType, MpavParameters p)
    {
        if (urgency == MpavUrgency.Critica)
        {
            return (MpavPlanMode.TodoDeUna, [d]);
        }

        if (urgency == MpavUrgency.Alta)
        {
            var n = Math.Clamp(months <= 0 ? 1 : months, 1, 3);
            var steps = new List<int>(n);
            var remaining = d;
            for (var i = 0; i < n && remaining > 0; i++)
            {
                var blocksLeft = n - i;
                var take = (int)Math.Ceiling(remaining / (double)blocksLeft);
                steps.Add(take);
                remaining -= take;
            }

            return (MpavPlanMode.Progresivo, steps);
        }

        if (urgency == MpavUrgency.Media)
        {
            if (baseType == MpavBase.Fraccionamiento)
            {
                var first = Math.Min(p.BloqueA * 100, (int)Math.Ceiling(d / 2.0));
                return (MpavPlanMode.Soft, SplitFirst(d, first));
            }

            return (MpavPlanMode.Flex, [d]);
        }

        // Baja
        if (baseType == MpavBase.Fraccionamiento)
        {
            return (MpavPlanMode.Fraccionamiento,
            [
                Math.Min(p.BloqueA * 100, d),
                d > p.BloqueA * 100 ? Math.Min(p.BloqueB * 100, d - p.BloqueA * 100) : 0,
                Math.Max(0, d - p.BloqueA * 100 - p.BloqueB * 100)
            ]);
        }

        if (baseType == MpavBase.FlexControlado)
        {
            var first = Math.Min(p.BloqueA * 100, d);
            return (MpavPlanMode.Flex, SplitFirst(d, first));
        }

        return (MpavPlanMode.Flex, [d]);
    }

    private static List<int> SplitFirst(int total, int first)
    {
        var steps = new List<int> { Math.Min(first, total) };
        if (total > first) steps.Add(total - first);
        return steps;
    }

    private static bool IsMandatory(string mode, int index) =>
        index < 2 && mode is MpavPlanMode.Fraccionamiento or MpavPlanMode.Progresivo;
}
