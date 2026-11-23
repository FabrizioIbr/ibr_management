using Ibr.Domain.Entities;

namespace Ibr.Tests;

/// <summary>
/// Fórmula del Saldo en C4: Adelantadas NO se resta (es el mismo consumo físico que Tomadas) y
/// la bolsa Vencidas suma Acumuladas.
/// </summary>
public sealed class VacationLedgerBalanceTests
{
    [Fact]
    public void Legales_no_descuenta_adelantadas_por_duplicado()
    {
        // Caso Martha Pilco 6710 · 2026-2027: Tomadas 5 = Adelantadas 5, Truncas 26.5.
        var row = new VacationLedgerFinal
        {
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 0m,
            TakenDays = 5m,
            AdvancedDays = 5m,
            TruncatedDays = 26.5m,
            PendingBalance = 16.5m, // resultado de la fórmula antigua con doble resta
        };

        VacationLedgerBalance.Recalculate(row);

        Assert.Equal(21.5m, row.PendingBalance);
    }

    [Fact]
    public void Legales_usa_ganadas_tomadas_compensadas_vencidas_y_truncas()
    {
        var row = new VacationLedgerFinal
        {
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            TakenDays = 5m,
            CompensatedDays = 3m,
            ExpiredDays = 12m,
            TruncatedDays = 26.5m,
        };

        VacationLedgerBalance.Recalculate(row);

        Assert.Equal(36.5m, row.PendingBalance);
    }

    [Fact]
    public void Vencidas_suma_acumuladas_del_convenio()
    {
        var row = new VacationLedgerFinal
        {
            BagType = VacationLedgerCategory.LegalesVencidas,
            EarnedDays = 23m,
            TakenDays = 7m,
            CompensatedDays = 16m,
            AccumulatedDays = 4m,
            PendingBalance = 27.5m,
        };

        VacationLedgerBalance.Recalculate(row);

        // 23 − 7 − 16 + 4 = 4.
        Assert.Equal(4m, row.PendingBalance);
    }

    [Fact]
    public void Acumuladas_conserva_el_saldo_reportado()
    {
        var row = new VacationLedgerFinal
        {
            BagType = VacationLedgerCategory.LegalesAcumuladas,
            EarnedDays = 30m,
            TakenDays = 5m,
            PendingBalance = 9m,
        };

        VacationLedgerBalance.Recalculate(row);

        Assert.Equal(9m, row.PendingBalance);
    }
}
