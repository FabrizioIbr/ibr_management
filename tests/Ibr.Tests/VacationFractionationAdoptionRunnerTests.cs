using Ibr.Application.Vacations.Fractionation;

public sealed class VacationFractionationAdoptionRunnerTests
{
    private static readonly Candidate Candidate = new(
        12, "BUK:12:2020-01-01", "2024-2025", VacationFractionationPolicy.FixedFlexible7815,
        null, "v1", "Acreditación conciliada", "FixedFlexible7815");

    private static VacationFractionationPersistedPolicy Persisted(Candidate candidate, string reason = "Acreditación conciliada") => new(
        candidate.EmployeeId, candidate.VinculoLaboralId, candidate.EarningPeriodId, candidate.Policy,
        candidate.PolicyVersion, candidate.SpecialEntitlement, DateTime.UnixEpoch, reason, candidate.Origin,
        7, "actor@example.com", null, null, null);

    [Fact]
    public void Existing_identical_policy_is_reported_as_already_adopted()
    {
        Assert.Equal(AdoptionOutcome.YaAdoptado,
            AdoptionExistingPolicy.Classify(Persisted(Candidate), Candidate, 7, " ACTOR@example.com "));
    }

    [Fact]
    public void Existing_incompatible_policy_is_reported_as_conflict()
    {
        Assert.Equal(AdoptionOutcome.Conflicto,
            AdoptionExistingPolicy.Classify(Persisted(Candidate, "otro motivo"), Candidate, 7, "actor@example.com"));
    }

    [Fact]
    public void Rejection_is_distinct_from_already_adopted()
    {
        Assert.NotEqual(AdoptionOutcome.YaAdoptado, AdoptionOutcome.Rechazado);
        var results = new AdoptionRunResults();
        results.Add(AdoptionOutcome.Rechazado);
        Assert.Equal(1, results.Summary.Rechazados);
        Assert.Equal(0, results.Summary.YaAdoptados);
    }

    [Theory]
    [InlineData(AdoptionOutcome.Rechazado, 1)]
    [InlineData(AdoptionOutcome.Conflicto, 1)]
    [InlineData(AdoptionOutcome.Error, 1)]
    [InlineData(AdoptionOutcome.Insertado, 0)]
    [InlineData(AdoptionOutcome.YaAdoptado, 0)]
    [InlineData(AdoptionOutcome.Simulado, 0)]
    public void Exit_code_reflects_rejected_conflicts_and_errors(AdoptionOutcome outcome, int expected)
    {
        var results = new AdoptionRunResults();
        results.Add(outcome);
        Assert.Equal(expected, results.Summary.ExitCode);
    }

    [Fact]
    public void Destination_validation_checks_server_and_database()
    {
        Assert.True(AdoptionTarget.Matches("tcp:sql.example.com.", "sql.example.com"));
        Assert.False(AdoptionTarget.Matches("sql-other.example.com", "sql.example.com"));
        Assert.False(AdoptionTarget.Matches("production", "test"));
    }
}
