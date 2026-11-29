using Ibr.Application.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

/// <summary>
/// Periodos por aniversario de ingreso: N inicia en HireDate + (N-1) años y termina en
/// HireDate + N años - 1 día. La etiqueta es AAAA-AAAA y Adelantada solo aplica al periodo 1.
/// </summary>
public sealed class VacationPeriodResolverTests
{
    private static readonly DateOnly HireDate = new(2024, 10, 4);

    [Fact]
    public void Solicitud_2026_06_22_cae_en_2025_2026_y_no_es_adelantada()
    {
        var period = VacationPeriodResolver.Resolve(new DateOnly(2026, 6, 22), HireDate);

        Assert.NotNull(period);
        Assert.Equal("2025-2026", period!.Label);
        Assert.Equal(2, period.Index);
        Assert.False(period.IsFirst);
    }

    [Fact]
    public void Solicitud_2025_03_15_cae_en_2024_2025_y_es_adelantada()
    {
        var period = VacationPeriodResolver.Resolve(new DateOnly(2025, 3, 15), HireDate);

        Assert.NotNull(period);
        Assert.Equal("2024-2025", period!.Label);
        Assert.Equal(1, period.Index);
        Assert.True(period.IsFirst);
    }

    [Theory]
    [InlineData("2025-10-03", "2024-2025", 1)]
    [InlineData("2025-10-04", "2025-2026", 2)]
    [InlineData("2026-10-03", "2025-2026", 2)]
    [InlineData("2026-10-04", "2026-2027", 3)]
    public void Limites_de_aniversario(string date, string label, int index)
    {
        var period = VacationPeriodResolver.Resolve(DateOnly.Parse(date), HireDate);

        Assert.NotNull(period);
        Assert.Equal(label, period!.Label);
        Assert.Equal(index, period.Index);
    }

    [Fact]
    public void Ancla_1_enero_usa_la_etiqueta_del_maestro_yyyy_mas_uno()
    {
        var period = VacationPeriodResolver.Resolve(new DateOnly(2026, 11, 27), new DateOnly(2020, 1, 1));

        Assert.NotNull(period);
        Assert.Equal("2026-2027", period!.Label);
        Assert.Equal(new DateOnly(2026, 1, 1), period.Start);
        Assert.Equal(new DateOnly(2026, 12, 31), period.End);
    }

    [Fact]
    public void Reingreso_usa_el_hiredate_del_periodo_abierto()
    {
        var periods = new[]
        {
            new EmployeePeriod
            {
                EmployeeId = 1,
                PreviousHireDate = new DateOnly(2021, 1, 10),
                TerminationDate = new DateOnly(2023, 6, 30),
            },
            new EmployeePeriod
            {
                EmployeeId = 1,
                PreviousHireDate = new DateOnly(2025, 1, 15),
                TerminationDate = null,
            },
        };

        var anchor = VacationPeriodResolver.ResolveAnchor(new DateOnly(2019, 5, 1), periods);
        var period = VacationPeriodResolver.Resolve(new DateOnly(2025, 6, 1), anchor!.Value);

        Assert.Equal(new DateOnly(2025, 1, 15), anchor);
        Assert.Equal("2025-2026", period!.Label);
        Assert.True(period.IsFirst);
    }

    [Fact]
    public void Genera_desde_el_ingreso_hasta_el_actual_y_el_siguiente()
    {
        var periods = VacationPeriodResolver.Generate(HireDate, new DateOnly(2026, 11, 23));

        Assert.Equal(
            ["2024-2025", "2025-2026", "2026-2027", "2027-2028"],
            periods.Select(period => period.Label));
        Assert.True(periods[0].IsFirst);
        Assert.All(periods.Skip(1), period => Assert.False(period.IsFirst));
    }

    [Fact]
    public void Dropdown_solo_hasta_el_periodo_actual()
    {
        var periods = VacationPeriodResolver.Generate(HireDate, new DateOnly(2026, 11, 23), extraFuture: 0);

        Assert.Equal(
            ["2024-2025", "2025-2026", "2026-2027"],
            periods.Select(period => period.Label));
    }
}
