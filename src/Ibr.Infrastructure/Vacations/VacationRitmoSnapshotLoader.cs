using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Infrastructure.Persistence;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Única fuente para S bruto y Existentes. S bruto es el objetivo de planificación del motor;
/// Existentes sale de la misma <see cref="PlanningCoverageBuilder"/> que alimenta la matriz.
/// Las solicitudes BUK no conciliadas y los planes espejo no se incluyen aquí.
/// </summary>
public static class VacationRitmoSnapshotLoader
{
    public static async Task<RitmoSnapshot> LoadAsync(
        IbrDbContext db,
        VacationMatrizRowDto row,
        DateOnly asOf,
        int? excludePlanId,
        DateOnly? historicalRegularizationStart = null,
        CancellationToken cancellationToken = default)
    {
        var coverage = await PlanningCoverageReader.LoadAsync(
            db,
            row.EmployeeId,
            asOf,
            row.DiasEnRiesgo,
            excludePlanId,
            officialAvailableDays: null,
            historicalRegularizationStart,
            cancellationToken);

        var existentes = coverage.CoverageItems
            .Where(item => item.EndDate >= asOf)
            .OrderBy(item => item.StartDate)
            .ThenBy(item => item.EndDate)
            .Select(item => new ExistenteRitmo(
                item.StartDate,
                item.EndDate,
                item.PlanId,
                item.Kind,
                EsOficial: true))
            .ToList();

        // S bruto es la base de planificación: cobertura total + pendiente de planificación.
        // No es el saldo oficial neto; UsableNow sigue viniendo de C4.
        var sBruto = PlanningCents.FromDays(row.PlanningCoveredDays + row.PendingPlanningDays);
        var existenteCents = existentes.Sum(item =>
            PlanningCents.FromDays(item.Fin.DayNumber - item.Inicio.DayNumber + 1));
        var neto = Math.Max(0, sBruto - existenteCents);

        return new RitmoSnapshot(sBruto, existenteCents, neto, existentes);
    }
}
