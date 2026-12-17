using Ibr.Application.Vacations.Indicators;

namespace Ibr.Tests;

public sealed class IndicatorOperationalPendingTests
{
    [Fact]
    public void Usa_saldo_vigente_net_de_reservas_sin_restar_cobertura_historica()
    {
        // El saldo legal 21 menos la reserva aprobada 1 llega a la matriz como 20.
        // La cobertura capturada incluye un consumo que ya está reflejado en ese saldo.
        Assert.Equal(20m, IndicatorOperationalPending.Calculate(saldoDisponible: 20m, planificacionLocalVigente: 0m));
    }

    [Theory]
    [InlineData(20, 2, 18)]
    [InlineData(12, 4, 8)]
    [InlineData(20, 20, 0)]
    [InlineData(20, 24, 0)]
    [InlineData(-2, 0, 0)]
    public void Descuenta_solo_planes_locales_validos_y_no_puede_ser_negativo(
        decimal saldoDisponible,
        decimal planificacionLocalVigente,
        decimal expected)
    {
        Assert.Equal(expected, IndicatorOperationalPending.Calculate(saldoDisponible, planificacionLocalVigente));
    }
}
