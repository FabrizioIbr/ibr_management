using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Planning;
using Ibr.Infrastructure.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

public sealed class VacationFractionationInventoryExportTests
{
    [Fact]
    public void Diagnostico_duplicado_material_se_marca_como_conflicto_y_bloquea_adopcion()
    {
        var first = Diagnostic(30m, 30m, 30m);
        var conflicting = Diagnostic(28m, 28m, 28m);

        var resolution = VacationFractionationInventoryExport.ResolveDiagnosticIdentities([first, conflicting]);
        var diagnostic = Assert.Single(resolution.Diagnostics).Value;

        Assert.Single(resolution.Conflicts);
        Assert.Equal(VacationFractionationPolicy.ReviewRequired, diagnostic.Policy);
        Assert.Equal(VacationFractionationFunctionalState.IdentityAmbiguous, diagnostic.FunctionalState);
        Assert.Equal(0m, diagnostic.AuthorizedAvailability);
        Assert.Equal(0m, diagnostic.ProjectedAvailability);
        Assert.Contains(diagnostic.Issues, issue =>
            issue.Type == VacationFractionationIssueType.IdentityAmbiguous
            && issue.Detail.Contains("nominal=30", StringComparison.Ordinal)
            && issue.Detail.Contains("nominal=28", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ExpiredDaysPolicy.Freeze, "ExpiredFreeze", 0)]
    [InlineData(ExpiredDaysPolicy.Carry, "ExpiredCarry", 12)]
    public void Ledger_vencido_aparece_en_CSV_con_estado_y_disponibilidad_correctos(
        ExpiredDaysPolicy policy,
        string expectedState,
        decimal expectedAvailability)
    {
        var expiredLedger = new VacationLedgerFinal
        {
            Id = 31674,
            EmployeeId = 6761,
            Period = "2025-2026",
            BagType = VacationLedgerCategory.LegalesVencidas,
            PendingBalance = 12m,
            IsCurrent = true,
            VinculoLaboralId = "BUK:6761:2019-02-04",
            EarningPeriodId = "2025-2026",
            CalculatedAt = new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc)
        };

        var selected = VacationFractionationInventoryExport.MergeCurrentRows([], [expiredLedger]);
        var ledger = Assert.Single(selected);
        var state = VacationFractionationInventoryExport.GetExpiredState(policy).ToString();
        var csv = VacationFractionationInventoryExport.BuildCsv(
        [
            new VacationFractionationInventoryRow(
                6761, ledger.Id, ledger.VinculoLaboralId!, ledger.EarningPeriodId!, state,
                30m, 30m, 0m, 0m, 0m, ledger.PendingBalance, "FixedFlexible7815", "Vencido",
                0m, 7m, 0m, 8m, 0m, 15m, 0m, 0m, expectedAvailability, 0m,
                state, string.Empty, string.Empty, 0m, 0m, 0m, expectedAvailability, expectedAvailability,
                0m, false, string.Empty, false)
        ]);

        Assert.Contains("6761,31674,BUK:6761:2019-02-04,2025-2026," + expectedState, csv);
        Assert.Contains("," + expectedAvailability.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",", csv);
    }

    private static VacationFractionationDiagnostic Diagnostic(decimal nominal, decimal recognized, decimal balance) =>
        new(
            6682,
            "BUK:6682:2022-05-02",
            "2022-2023",
            "2022-2023",
            VacationFractionationPolicy.FixedFlexible7815,
            "test",
            nominal,
            recognized,
            15m,
            0m,
            new(VacationFractionationBlock.Fixed7, 7m, 0m, 0m, 0m, 0m, 7m),
            new(VacationFractionationBlock.Fixed8, 8m, 0m, 0m, 0m, 0m, 8m),
            new(VacationFractionationBlock.Flexible, 15m, 0m, 0m, 0m, 0m, 15m),
            balance,
            balance,
            15m,
            true,
            false,
            [],
            ProjectedAvailability: recognized,
            AuthorizedAvailability: balance);
}
