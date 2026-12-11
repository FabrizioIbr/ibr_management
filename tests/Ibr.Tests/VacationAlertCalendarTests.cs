using Ibr.Application.Vacations.Alerts;

namespace Ibr.Tests;

public sealed class VacationAlertCalendarTests
{
    [Theory]
    [InlineData(2027, 1, 15, 25, 30)]
    [InlineData(2027, 6, 15, 25, 30)]
    [InlineData(2027, 12, 15, 25, 30)]
    public void Mes_regular_usa_informe_15_planificacion_25_registro_30(int year, int month, int report, int planning, int registry)
    {
        var period = new DateOnly(year, month, 1);

        Assert.Equal(new DateOnly(year, month, report), VacationAlertCalendar.FechaInforme(period));
        Assert.Equal(new DateOnly(year, month, planning), VacationAlertCalendar.FechaLimitePlanificacion(period));
        Assert.Equal(new DateOnly(year, month, registry), VacationAlertCalendar.FechaLimiteRegistroBuk(period));
    }

    [Fact]
    public void Febrero_adelanta_planificacion_23_y_registro_28()
    {
        var period = new DateOnly(2027, 2, 1);

        Assert.Equal(new DateOnly(2027, 2, 15), VacationAlertCalendar.FechaInforme(period));
        Assert.Equal(new DateOnly(2027, 2, 23), VacationAlertCalendar.FechaLimitePlanificacion(period));
        Assert.Equal(new DateOnly(2027, 2, 28), VacationAlertCalendar.FechaLimiteRegistroBuk(period));
    }

    [Fact]
    public void Es_fecha_informe_solo_el_dia_15()
    {
        Assert.True(VacationAlertCalendar.EsFechaInforme(new DateOnly(2027, 2, 15)));
        Assert.False(VacationAlertCalendar.EsFechaInforme(new DateOnly(2027, 2, 14)));
        Assert.False(VacationAlertCalendar.EsFechaInforme(new DateOnly(2027, 2, 23)));
    }

    [Fact]
    public void Proximo_informe_salta_al_mes_siguiente_si_ya_paso_el_15()
    {
        Assert.Equal(
            new DateOnly(2027, 3, 15),
            VacationAlertCalendar.ProximoInforme(new DateOnly(2027, 2, 16)));
        Assert.Equal(
            new DateOnly(2027, 2, 15),
            VacationAlertCalendar.ProximoInforme(new DateOnly(2027, 2, 15)));
    }
}
