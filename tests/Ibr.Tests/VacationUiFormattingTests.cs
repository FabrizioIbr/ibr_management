using Ibr.Web.Components.Portals;

namespace Ibr.Tests;

public sealed class VacationUiFormattingTests
{
    [Fact]
    public void Days_conserva_redondeo_matematico_a_dos_decimales()
    {
        Assert.Equal("25.67", VacationUi.Days(25.6667m));
        Assert.Equal("12", VacationUi.Days(11.9967m));
        Assert.Equal("9.59", VacationUi.Days(9.5900m));
        Assert.Equal("—", VacationUi.Days((decimal?)null));
    }

    [Fact]
    public void ExactDays_conserva_precision_contable_de_hasta_cuatro_decimales()
    {
        Assert.Equal("25.6667", VacationUi.ExactDays(25.6667m));
        Assert.Equal("11.9967", VacationUi.ExactDays(11.9967m));
        Assert.Equal("9.59", VacationUi.ExactDays(9.5900m));
        Assert.Equal("Valor exacto: 25.6667 días", VacationUi.ExactDaysTitle(25.6667m));
        Assert.Null(VacationUi.ExactDaysTitle((decimal?)null));
    }
}
