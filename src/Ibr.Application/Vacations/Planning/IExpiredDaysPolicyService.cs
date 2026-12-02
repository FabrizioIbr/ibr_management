using Ibr.Application.Vacations.Indicators;

namespace Ibr.Application.Vacations.Planning;

/// <summary>
/// Fuente única de la política mensual Carry/Freeze. La vigencia se resuelve por mes
/// calendario y nunca cambia dentro del mismo mes.
/// </summary>
public interface IExpiredDaysPolicyService
{
    ExpiredDaysPolicy GetForMonth(YearMonth month);

    ExpiredDaysPolicy GetForMonth(DateOnly date) => GetForMonth(YearMonth.Of(date));

    /// <summary>Invalida la caché tras registrar una nueva vigencia.</summary>
    void Invalidate();
}
