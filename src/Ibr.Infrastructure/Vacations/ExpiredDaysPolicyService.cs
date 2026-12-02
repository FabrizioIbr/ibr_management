using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Resuelve la política mensual desde <c>Indicadores_PoliticaVencidos</c>. La tabla es una
/// línea de tiempo: gana la última fila con <c>VigenteDesde</c> menor o igual al primer día
/// del mes consultado. La caché es corta porque los cambios son manuales y poco frecuentes.
/// </summary>
internal sealed class ExpiredDaysPolicyService(IDbContextFactory<IbrDbContext> dbContextFactory) : IExpiredDaysPolicyService
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);
    private readonly object _gate = new();
    private IReadOnlyList<IndicatorPolicyMonth> _rows = [];
    private DateTime _loadedAt = DateTime.MinValue;

    public ExpiredDaysPolicy GetForMonth(YearMonth month)
    {
        lock (_gate)
        {
            if (DateTime.UtcNow - _loadedAt > CacheDuration)
            {
                using var db = dbContextFactory.CreateDbContext();
                _rows = db.IndicatorPolicies
                    .AsNoTracking()
                    .OrderBy(policy => policy.EffectiveFrom)
                    .ToList();
                _loadedAt = DateTime.UtcNow;
            }

            var monthStart = month.FirstDay;
            var row = _rows.LastOrDefault(policy => policy.EffectiveFrom <= monthStart);
            return string.Equals(row?.Policy, IndicatorPolicyCode.Freeze, StringComparison.OrdinalIgnoreCase)
                ? ExpiredDaysPolicy.Freeze
                : ExpiredDaysPolicy.Carry;
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _loadedAt = DateTime.MinValue;
        }
    }
}
