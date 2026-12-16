using Ibr.Application.Ceses;
using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

public sealed record VacationOpeningCorrectedScenario(
    IReadOnlyList<VacationOpeningCandidateResult> Items,
    IReadOnlyList<VacationOpeningStageAssignment> Assignments);

/// <summary>
/// Convierte la corrección FIFO/AC-VN en el mismo contrato que consume el escritor Temp.
/// La corrida nueva conserva el vínculo, la confianza y la evidencia; solo cambia la imputación
/// por período y agrega la protección AC-VN acreditada.
/// </summary>
public static class VacationOpeningCorrectedScenarioBuilder
{
    public static VacationOpeningCorrectedScenario Build(
        VacationOpeningFifoCorrection.Result correction,
        int openingRunId,
        IReadOnlyList<VacationOpeningStageAssignment> originalAssignments)
    {
        var items = new List<VacationOpeningCandidateResult>();
        var assignments = new List<VacationOpeningStageAssignment>();

        foreach (var employee in correction.Employees)
        {
            foreach (var period in employee.Periods)
            {
                var ledgerType = period.Category == VacationLedgerCategory.LegalesAcumuladas
                    ? VacationLedgerCategory.LegalesVencidas
                    : period.Category;
                var movementBag = ToMovementBag(period.Category);
                var goceSolicitudes = period.GoceSolicitudesAfter;
                var goce = period.GoceMacro + goceSolicitudes;
                var sourceHash = CesesClaves.Sha256(
                    "OpeningCorrected",
                    openingRunId,
                    employee.EmployeeId,
                    employee.VinculoLaboralId,
                    period.Period,
                    period.AfterPending,
                    period.Acumuladas,
                    goce);

                items.Add(new VacationOpeningCandidateResult(
                    EmployeeId: employee.EmployeeId,
                    VinculoLaboralId: employee.VinculoLaboralId,
                    Period: period.Period,
                    Bag: movementBag,
                    Confidence: employee.Confidence,
                    Status: employee.AutomaticBlocked ? "Revision" : "Aceptado",
                    Reason: employee.AutomaticBlocked
                        ? "Baja confianza: operaciones automáticas bloqueadas."
                        : null,
                    DerechosGenerados: period.Derechos,
                    TruncasGeneradas: period.Truncas,
                    GoceEfectivo: goce,
                    Compensaciones: period.Compensaciones,
                    ReservasAprobadas: period.Reservas,
                    Neto: period.AfterPending,
                    Suspense: 0m,
                    BukBalance: null,
                    BukDifference: null,
                    PostingKey: $"Opening:{openingRunId}:{employee.EmployeeId}:{period.Period}:Legales:corrected",
                    SourceHash: sourceHash,
                    RequiresReview: employee.AutomaticBlocked,
                    IsSuspense: false,
                    GoceMacro: period.GoceMacro,
                    GoceSolicitudes: goceSolicitudes,
                    Acumuladas: period.Acumuladas,
                    LedgerType: ledgerType));
            }

            if (employee.Suspense != 0m)
            {
                items.Add(new VacationOpeningCandidateResult(
                    EmployeeId: employee.EmployeeId,
                    VinculoLaboralId: employee.VinculoLaboralId,
                    Period: string.Empty,
                    Bag: VacationMovementBag.Legales,
                    Confidence: employee.Confidence,
                    Status: employee.AutomaticBlocked ? "Revision" : "Aceptado",
                    Reason: employee.AutomaticBlocked
                        ? "Baja confianza: operaciones automáticas bloqueadas."
                        : null,
                    DerechosGenerados: 0m,
                    TruncasGeneradas: 0m,
                    GoceEfectivo: 0m,
                    Compensaciones: 0m,
                    ReservasAprobadas: 0m,
                    Neto: 0m,
                    Suspense: employee.Suspense,
                    BukBalance: null,
                    BukDifference: null,
                    PostingKey: $"Opening:{openingRunId}:{employee.EmployeeId}:suspense:corrected",
                    SourceHash: CesesClaves.Sha256(
                        "OpeningCorrectedSuspense", openingRunId, employee.EmployeeId, employee.Suspense),
                    RequiresReview: employee.AutomaticBlocked,
                    IsSuspense: true,
                    GoceMacro: 0m,
                    GoceSolicitudes: 0m,
                    Acumuladas: 0m,
                    LedgerType: VacationLedgerCategory.Legales));
            }

            if (employee.AutomaticBlocked)
            {
                foreach (var original in originalAssignments.Where(item => item.EmployeeId == employee.EmployeeId))
                {
                    assignments.Add(original);
                }
            }
            else
            {
                foreach (var request in employee.Requests)
                {
                    foreach (var allocation in request.Allocations.Where(item => item.Days > 0m))
                    {
                        assignments.Add(new VacationOpeningStageAssignment(
                            employee.EmployeeId,
                            request.VacationId,
                            employee.VinculoLaboralId,
                            allocation.Period,
                            ToMovementBag(allocation.BagType),
                            allocation.Days));
                    }
                }
            }
        }

        return new VacationOpeningCorrectedScenario(items, assignments);
    }

    private static string ToMovementBag(string ledgerBag) => ledgerBag switch
    {
        VacationLedgerCategory.LegalesVencidas => VacationMovementBag.LegalesVencidas,
        VacationLedgerCategory.LegalesAcumuladas => VacationMovementBag.LegalesVencidas,
        _ => VacationMovementBag.Legales,
    };
}
