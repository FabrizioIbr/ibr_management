using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Vacations;

namespace Ibr.Tests;

public sealed class PlanningDataSourceTests
{
    private static readonly IReadOnlyList<LedgerBalanceRow> Rows =
    [
        new(VacationLedgerCategory.Legales, PendingBalance: 30m, TruncatedDays: 0.5m, AccumulatedDays: 0m),
        new(VacationLedgerCategory.LegalesVencidas, PendingBalance: 20m, TruncatedDays: 0m, AccumulatedDays: 5m),
        new(VacationLedgerCategory.LegalesAcumuladas, PendingBalance: 10m, TruncatedDays: 0m, AccumulatedDays: 0m)
    ];

    [Fact]
    public void C4_clasifica_legal_vencida_y_acumuladas_por_bolsa()
    {
        var input = VacationPlanningDataSource.Classify(Rows, ExpiredDaysPolicy.Carry);

        Assert.Equal(2950, input.LegalCurrentCents);
        Assert.Equal(50, input.TruncasCurrentCents);
        Assert.Equal(0, input.AcumuladasCurrentCents);
        Assert.Equal(1500, input.LegalExpiredCents);
        Assert.Equal(1500, input.AcumuladasExpiredCents);
    }

    [Fact]
    public void CARRY_incluye_todo_y_FREEZE_excluye_solo_legal_vencida()
    {
        var carry = AvailabilityCalculator.Calculate(
            VacationPlanningDataSource.Classify(Rows, ExpiredDaysPolicy.Carry));
        var freeze = AvailabilityCalculator.Calculate(
            VacationPlanningDataSource.Classify(Rows, ExpiredDaysPolicy.Freeze));

        Assert.Equal(6000, carry.UsableCents);
        Assert.Equal(4500, freeze.UsableCents);
        Assert.Equal(1500, freeze.ExcludedVencidasCents);
    }
}
