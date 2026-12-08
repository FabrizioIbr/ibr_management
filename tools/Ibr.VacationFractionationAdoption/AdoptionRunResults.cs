using Ibr.Application.Vacations.Fractionation;

public enum AdoptionOutcome
{
    Simulado,
    Insertado,
    YaAdoptado,
    Rechazado,
    Conflicto,
    Error
}

internal sealed record Candidate(
    int EmployeeId,
    string VinculoLaboralId,
    string EarningPeriodId,
    VacationFractionationPolicy Policy,
    decimal? SpecialEntitlement,
    string PolicyVersion,
    string Reason,
    string Origin);

internal sealed record AdoptionRunSummary(
    int Procesados,
    int Insertados,
    int YaAdoptados,
    int Rechazados,
    int Conflictos,
    int Errores,
    int Simulados)
{
    public int ExitCode => Rechazados == 0 && Conflictos == 0 && Errores == 0 ? 0 : 1;
}

internal sealed class AdoptionRunResults
{
    private int _processed;
    private int _inserted;
    private int _alreadyAdopted;
    private int _rejected;
    private int _conflicts;
    private int _errors;
    private int _simulated;

    public AdoptionRunSummary Summary => new(
        _processed, _inserted, _alreadyAdopted, _rejected, _conflicts, _errors, _simulated);

    public void Add(AdoptionOutcome outcome)
    {
        _processed++;
        switch (outcome)
        {
            case AdoptionOutcome.Insertado: _inserted++; break;
            case AdoptionOutcome.YaAdoptado: _alreadyAdopted++; break;
            case AdoptionOutcome.Rechazado: _rejected++; break;
            case AdoptionOutcome.Conflicto: _conflicts++; break;
            case AdoptionOutcome.Error: _errors++; break;
            case AdoptionOutcome.Simulado: _simulated++; break;
        }
    }
}

internal static class AdoptionExistingPolicy
{
    public static AdoptionOutcome Classify(
        VacationFractionationPersistedPolicy existing,
        Candidate candidate,
        int? actorEmployeeId,
        string? actorEmail) =>
        existing.Policy == candidate.Policy
        && string.Equals(existing.PolicyVersion, candidate.PolicyVersion.Trim(), StringComparison.Ordinal)
        && existing.SpecialEntitlement == candidate.SpecialEntitlement
        && string.Equals(existing.Reason, candidate.Reason.Trim(), StringComparison.Ordinal)
        && string.Equals(existing.Origin, candidate.Origin.Trim(), StringComparison.Ordinal)
        && existing.ResponsibleEmployeeId == actorEmployeeId
        && string.Equals(NormalizeEmail(existing.ResponsibleEmail), NormalizeEmail(actorEmail), StringComparison.OrdinalIgnoreCase)
            ? AdoptionOutcome.YaAdoptado
            : AdoptionOutcome.Conflicto;

    private static string? NormalizeEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) ? null : email.Trim();
}

internal static class AdoptionTarget
{
    public static bool Matches(string expected, string actual) =>
        string.Equals(Normalize(expected), Normalize(actual), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string value)
    {
        var normalized = value.Trim();
        if (normalized.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[4..];
        return normalized.TrimEnd('.');
    }
}

