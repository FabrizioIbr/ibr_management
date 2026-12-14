using System.Security.Cryptography;
using System.Text;

namespace Ibr.Application.Vacations.Indicators;

/// <summary>
/// Proyección determinista de necesidades. No persiste ni crea un segundo Ledger:
/// solo deriva una identidad estable desde la fila del Ledger V2 y su período/bolsa/vencimiento.
/// </summary>
public static class IndicatorNeedProjector
{
    public static string BuildKey(
        int employeeId,
        string? vinculoLaboralId,
        string? earningPeriodId,
        string period,
        string bag,
        DateOnly expiration,
        int? ledgerId = null)
    {
        var vinculo = Normalize(vinculoLaboralId);
        var earning = Normalize(earningPeriodId);
        var identity = string.Join('|',
            employeeId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            vinculo,
            earning,
            Normalize(period),
            Normalize(bag),
            expiration.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            string.IsNullOrWhiteSpace(vinculo) || string.IsNullOrWhiteSpace(earning)
                ? $"ledger:{ledgerId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}"
                : string.Empty);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Agrupa el desglose por identidad determinista. Una necesidad con identidad incompleta
    /// conserva el LedgerID en la clave para no fusionar filas ambiguas.
    /// </summary>
    public static IReadOnlyList<ProjectedNeed> Project(int employeeId, IEnumerable<IndicatorNeedBreakdown> needs)
    {
        ArgumentNullException.ThrowIfNull(needs);
        return needs
            .GroupBy(need => BuildKey(employeeId,
                need.EmploymentLinkId, need.EarningPeriodId, need.Period, need.BagType,
                need.Expiration, need.LedgerId))
            .Select(group =>
            {
                var first = group.First();
                return new ProjectedNeed(
                    group.Key,
                    first.LedgerId,
                    first.Period,
                    first.BagType,
                    first.EmploymentLinkId,
                    first.EarningPeriodId,
                    first.Expiration,
                    group.Sum(item => item.OverdueDays + item.UpcomingDays + item.TransitionDays),
                    string.IsNullOrWhiteSpace(first.EmploymentLinkId) || string.IsNullOrWhiteSpace(first.EarningPeriodId)
                        ? "IdentidadPendiente"
                        : "Resuelta");
            })
            .ToList();
    }

    private static string Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToUpperInvariant();
}

public sealed record ProjectedNeed(
    string NeedKey,
    int LedgerId,
    string Period,
    string Bag,
    string? VinculoLaboralId,
    string? EarningPeriodId,
    DateOnly Expiration,
    decimal Days,
    string IdentityState);

