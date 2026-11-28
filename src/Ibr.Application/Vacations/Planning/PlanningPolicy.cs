namespace Ibr.Application.Vacations.Planning;

public enum PolicyScope
{
    Global = 0,
    Team = 1,
    Employee = 2
}

/// <summary>Política versionada. Nada de estos valores vive hardcodeado en el motor.</summary>
public sealed record PlanningPolicy(
    string Id,
    PolicyScope Scope,
    string? ScopeId,
    DateOnly ValidFrom,
    DateOnly? ValidTo,
    int BloqueA = 7,
    int BloqueB = 8,
    int UmbralLibre = 15,
    int UmbralFlex = 10,
    int MesesUrgAlta = 3,
    int MesesUrgMedia = 6,
    int MaxAdelanto = 0,
    bool PermiteAdelanto = true,
    bool PermiteCancelarObligatorio = false,
    bool PermiteCancelarAprobado = true,
    int MaxConsecutivos = 3,
    int SeparacionMinimaDias = 1,
    int MargenBukDias = 7,
    int DiasParaEnviarPlan = 30,
    int MesesVencimiento = 6,
    int MesesSalvacion = 3,
    int HolguraBajaDias = 10,
    int HolguraHisteresisDias = 2,
    ExpiredDaysPolicy ExpiredDaysPolicy = ExpiredDaysPolicy.Carry,
    int MaxDiasEleccion = 5,
    int MesesProyeccion = 4)
{
    public bool IsTemporallyValid(DateOnly date) =>
        ValidFrom <= date && (ValidTo is null || date < ValidTo.Value);

    public bool Matches(PolicyScope scope, string? scopeId) =>
        Scope == scope && string.Equals(ScopeId ?? string.Empty, scopeId ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (ValidTo is { } limit && limit <= ValidFrom) errors.Add("VIGENCIA_INVALIDA");
        if (BloqueA <= 0) errors.Add("BLOQUE_A_INVALIDO");
        if (BloqueB <= 0) errors.Add("BLOQUE_B_INVALIDO");
        if (UmbralLibre < UmbralFlex) errors.Add("UMBRAL_LIBRE_MENOR_QUE_FLEX");
        if (MaxAdelanto < 0) errors.Add("MAX_ADELANTO_INVALIDO");
        if (MaxConsecutivos <= 0) errors.Add("MAX_CONSECUTIVOS_INVALIDO");
        if (SeparacionMinimaDias < 0) errors.Add("SEPARACION_INVALIDA");
        if (MargenBukDias < 0) errors.Add("MARGEN_BUK_INVALIDO");
        if (DiasParaEnviarPlan < 0) errors.Add("DIAS_ENVIO_INVALIDO");
        if (MesesSalvacion > MesesVencimiento) errors.Add("MESES_SALVACION_MAYOR_QUE_VENCIMIENTO");
        if (HolguraHisteresisDias < 0) errors.Add("HISTERESIS_INVALIDA");
        if (MaxDiasEleccion < 0) errors.Add("MAX_DIAS_ELECCION_INVALIDO");
        if (MesesProyeccion < 1) errors.Add("MESES_PROYECCION_INVALIDO");
        return errors;
    }
}

public sealed record PolicyResolution(
    PlanningPolicy? Policy,
    IReadOnlyList<string> Warnings,
    bool IsFallback);

/// <summary>Resuelve la política vigente: Empleado > Equipo > Global.</summary>
public static class PolicyResolver
{
    public static PolicyResolution Resolve(
        IEnumerable<PlanningPolicy> policies,
        int employeeId,
        string? teamId,
        DateOnly date)
    {
        var warnings = new List<string>();
        var active = policies.Where(policy => policy.IsTemporallyValid(date)).ToList();

        var invalid = active.Where(policy => policy.Validate().Count > 0).ToList();
        foreach (var policy in invalid)
        {
            warnings.Add($"POLITICA_INVALIDA:{policy.Id}:{string.Join(',', policy.Validate())}");
        }

        active = active.Except(invalid).ToList();

        foreach (var scope in new[] { PolicyScope.Employee, PolicyScope.Team, PolicyScope.Global })
        {
            var candidates = active.Where(policy => policy.Scope == scope).ToList();
            if (candidates.Count == 0) continue;

            var maxSpecific = candidates.Max(policy => policy.ValidFrom);
            var latest = candidates.Where(policy => policy.ValidFrom == maxSpecific).ToList();
            if (latest.Count > 1)
            {
                warnings.Add($"POLITICAS_SOLAPADAS:{scope}:{string.Join(',', latest.Select(policy => policy.Id))}");
                continue;
            }

            var selected = latest[0];
            if (scope == PolicyScope.Employee && !selected.Matches(PolicyScope.Employee, employeeId.ToString()))
            {
                warnings.Add($"POLITICA_EMPLEADO_NO_APLICA:{selected.Id}");
                continue;
            }

            if (scope == PolicyScope.Team && !selected.Matches(PolicyScope.Team, teamId))
            {
                warnings.Add($"POLITICA_EQUIPO_NO_APLICA:{selected.Id}");
                continue;
            }

            return new PolicyResolution(selected, warnings, IsFallback: false);
        }

        return new PolicyResolution(null, warnings, IsFallback: true);
    }
}

/// <summary>Calendario laboral administrado por Remuneraciones; se inyecta, no se hardcodea.</summary>
public sealed record LaborCalendar(
    string Id,
    IReadOnlySet<DateOnly> Holidays,
    IReadOnlySet<DayOfWeek> WorkDays)
{
    public bool IsWorkingDay(DateOnly date) =>
        WorkDays.Contains(date.DayOfWeek) && !Holidays.Contains(date);

    public int CalendarDaysBetween(DateOnly from, DateOnly to) =>
        Math.Max(0, to.DayNumber - from.DayNumber);
}

/// <summary>Devengo y T. El ajuste de tardanza es política, no código fijo.</summary>
public sealed record AccrualPolicy(
    decimal DaysPerMonth = 2.5m,
    int CapPerPeriod = 30,
    decimal TardanzaAdjustmentDays = 0m);

public static class PeriodEntitlementCalculator
{
    /// <summary>
    /// T desde C4: periodo cerrado usa Ganadas; periodo en curso usa Ganadas + Truncas.
    /// El ajuste de tardanza solo se resta si la política lo define.
    /// </summary>
    public static int TotalCents(decimal ganadas, decimal truncas, bool periodClosed, AccrualPolicy policy)
    {
        var total = periodClosed ? ganadas : ganadas + truncas;
        total -= policy.TardanzaAdjustmentDays;
        if (total < 0m) total = 0m;
        if (total > policy.CapPerPeriod) total = policy.CapPerPeriod;
        return PlanningCents.FromDays(total);
    }

    public static int AccruedCents(int monthsWorked, AccrualPolicy policy) =>
        PlanningCents.FromDays(Math.Min(policy.CapPerPeriod, policy.DaysPerMonth * monthsWorked));
}
