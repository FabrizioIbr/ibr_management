using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// La apertura se aprueba por lote, pero cada empleado conserva su certificación contable.
/// Una fila oficial con confianza Baja, o un asiento marcado para revisión, bloquea las
/// operaciones automáticas/FIFO de ese empleado sin bloquear la apertura de los demás.
/// </summary>
public static class VacationOpeningReviewPolicy
{
    public const string LowConfidence = "Baja";
    public const string ReviewState = "Revision";

    public static async Task<IReadOnlySet<int>> GetBlockedEmployeeIdsAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return new HashSet<int>();

        var byLedger = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId)
                          && row.IsCurrent
                          && row.Confidence == LowConfidence)
            .Select(row => row.EmployeeId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var byMovement = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente
                               && movement.ReviewState == ReviewState)
            .Select(movement => movement.EmployeeId)
            .Distinct()
            .ToListAsync(cancellationToken);

        return new HashSet<int>(byLedger.Concat(byMovement));
    }

    public static async Task<bool> IsBlockedAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken = default) =>
        (await GetBlockedEmployeeIdsAsync(db, [employeeId], cancellationToken)).Count > 0;

    /// <summary>
    /// Revisión heredada de la apertura histórica: el movimiento quedó en <c>Revision</c> únicamente
    /// porque su evidencia tenía clasificación <c>Baja</c>. Es información histórica de auditoría,
    /// no una incidencia operativa. Las revisiones por causas concretas conservan su bloqueo.
    /// </summary>
    public static bool IsInheritedOpeningReview(VacationMovement movement)
    {
        ArgumentNullException.ThrowIfNull(movement);
        return string.Equals(movement.ReviewState, ReviewState, StringComparison.Ordinal)
               && string.Equals(movement.SourceSystem, VacationMovementSource.Opening, StringComparison.Ordinal)
               && string.Equals(movement.Confidence, LowConfidence, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Revisión concreta (no heredada) de un empleado, proyectada para reutilizarse en varias
    /// validaciones por período/vínculo sin repetir la consulta.
    /// </summary>
    internal sealed record PendingReviewScope(
        string? Period,
        string? EarningPeriodId,
        string? VinculoLaboralId);

    /// <summary>
    /// Carga una sola vez las revisiones concretas del empleado. La consulta conserva la exclusión
    /// de revisiones heredadas de apertura por confianza Baja.
    /// </summary>
    internal static async Task<IReadOnlyList<PendingReviewScope>> GetPendingReviewScopesAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        return await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente
                               && movement.ReviewState == ReviewState
                               && !(movement.SourceSystem == VacationMovementSource.Opening
                                    && movement.Confidence == LowConfidence))
            .Select(movement => new PendingReviewScope(
                movement.Period,
                movement.EarningPeriodId,
                movement.VinculoLaboralId))
            .ToListAsync(cancellationToken);
    }

    internal static async Task<IReadOnlyDictionary<int, IReadOnlyList<PendingReviewScope>>> GetPendingReviewScopesAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<int, IReadOnlyList<PendingReviewScope>>();

        var rows = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente
                               && movement.ReviewState == ReviewState
                               && !(movement.SourceSystem == VacationMovementSource.Opening
                                    && movement.Confidence == LowConfidence))
            .Select(movement => new
            {
                movement.EmployeeId,
                Scope = new PendingReviewScope(
                    movement.Period,
                    movement.EarningPeriodId,
                    movement.VinculoLaboralId)
            })
            .ToListAsync(cancellationToken);

        return rows.GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyList<PendingReviewScope>)group.Select(row => row.Scope).ToList());
    }

    /// <summary>
    /// Evalúa en memoria exactamente la misma condición que <see cref="HasPendingReviewAsync"/>:
    /// alcance por período (columna <c>Periodo</c> o <c>EarningPeriodId</c>) y, si se indica,
    /// por vínculo laboral. Un vínculo nulo en el movimiento no restringe.
    /// </summary>
    internal static bool MatchesPendingReviewScope(
        IReadOnlyList<PendingReviewScope> scopes,
        string? vinculoLaboralId,
        string? earningPeriodId)
    {
        var vinculo = string.IsNullOrWhiteSpace(vinculoLaboralId) ? null : vinculoLaboralId.Trim();
        var period = string.IsNullOrWhiteSpace(earningPeriodId) ? null : earningPeriodId.Trim();

        foreach (var scope in scopes)
        {
            if (period is not null
                && !SameText(scope.Period, period)
                && !SameText(scope.EarningPeriodId, period))
            {
                continue;
            }

            if (vinculo is not null
                && scope.VinculoLaboralId is not null
                && !SameText(scope.VinculoLaboralId, vinculo))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Incidencia concreta que impide operar: un asiento vigente marcado para revisión, excluyendo
    /// las revisiones heredadas por clasificación de confianza de la apertura histórica. A
    /// diferencia de <see cref="IsBlockedAsync"/>, NO usa la clasificación Alta/Media/Baja como
    /// bloqueo. La operación se acota opcionalmente a un vínculo y período.
    /// </summary>
    public static async Task<bool> HasPendingReviewAsync(
        IbrDbContext db,
        int employeeId,
        string? vinculoLaboralId = null,
        string? earningPeriodId = null,
        CancellationToken cancellationToken = default)
    {
        var vinculo = string.IsNullOrWhiteSpace(vinculoLaboralId) ? null : vinculoLaboralId.Trim();
        var period = string.IsNullOrWhiteSpace(earningPeriodId) ? null : earningPeriodId.Trim();

        return await db.VacationMovements
            .AsNoTracking()
            .AnyAsync(movement => movement.EmployeeId == employeeId
                                  && movement.State == VacationMovementState.Vigente
                                  && movement.ReviewState == ReviewState
                                  // Una revisión heredada por confianza Baja no bloquea operaciones.
                                  && !(movement.SourceSystem == VacationMovementSource.Opening
                                       && movement.Confidence == LowConfidence)
                                  && (period == null
                                      || movement.Period == period
                                      || movement.EarningPeriodId == period)
                                  && (vinculo == null
                                      || movement.VinculoLaboralId == null
                                      || movement.VinculoLaboralId == vinculo),
                cancellationToken);
    }

    /// <summary>
    /// Bloqueo acotado a un período/vínculo: una revisión histórica de OTRO período no congela
    /// el devengo actual. Solo bloquea si hay un movimiento vigente de ese período/vínculo en
    /// revisión (incidencia concreta); la clasificación histórica de confianza no bloquea.
    /// </summary>
    public static async Task<bool> IsBlockedForPeriodAsync(
        IbrDbContext db,
        int employeeId,
        string? vinculoLaboralId,
        string earningPeriodId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(earningPeriodId)) return await IsBlockedAsync(db, employeeId, cancellationToken);

        return await HasPendingReviewAsync(db, employeeId, vinculoLaboralId, earningPeriodId, cancellationToken);
    }

    private static bool SameText(string? left, string? right) =>
        string.Equals(left?.Trim(), right, StringComparison.OrdinalIgnoreCase);
}
