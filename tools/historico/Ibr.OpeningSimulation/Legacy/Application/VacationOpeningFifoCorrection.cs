using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

/// <summary>
/// Corrección local de la imputación por período del OpeningRun. No escribe ni crea un motor:
/// usa el FIFO V2 de <see cref="VacationLedgerAccounts"/> cuando la solicitud no trae período
/// acreditado. Las reservas y el suspense se conservan una sola vez, fuera del FIFO.
/// </summary>
public static class VacationOpeningFifoCorrection
{
    public sealed record RequestResult(
        int VacationId,
        DateOnly Start,
        decimal Days,
        IReadOnlyList<VacationLedgerFifoAllocation> Allocations,
        decimal Unallocated);

    public sealed record PeriodResult(
        string Period,
        DateOnly? Start,
        DateOnly? End,
        DateOnly? MaxUseDate,
        string Category,
        decimal BeforePending,
        decimal AfterPending,
        decimal Derechos,
        decimal Truncas,
        decimal Compensaciones,
        decimal Reservas,
        decimal GoceMacro,
        decimal GoceSolicitudesBefore,
        decimal GoceSolicitudesAfter,
        decimal Acumuladas,
        bool AcVnProtected,
        decimal Available);

    public sealed record EmployeeResult(
        int EmployeeId,
        string VinculoLaboralId,
        string Confidence,
        bool AutomaticBlocked,
        IReadOnlyList<PeriodResult> Periods,
        IReadOnlyList<RequestResult> Requests,
        decimal Suspense,
        decimal Unallocated,
        decimal BeforeTotal,
        decimal AfterTotal,
        decimal BeforeAvailable,
        decimal AfterAvailable);

    public sealed record Result(
        IReadOnlyList<EmployeeResult> Employees,
        decimal BeforeTotal,
        decimal AfterTotal,
        decimal BeforeAvailable,
        decimal AfterAvailable,
        decimal Requests,
        decimal RequestDays,
        decimal UnallocatedDays,
        decimal SuspenseDays);

    public static Result Apply(
        IReadOnlyList<VacationOpeningCandidateResult> items,
        IReadOnlyList<VacationOpeningRequestEvidence> requests,
        IReadOnlyList<VacationOpeningEmployeeSource> employees,
        IReadOnlySet<(int EmployeeId, string Period)> acVnProtectedPeriods,
        DateOnly cutoff)
    {
        var employeeMap = employees.ToDictionary(employee => employee.EmployeeId);
        var requestMap = requests
            .Where(request => request.DaysGoce > 0m)
            .GroupBy(request => request.EmployeeId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(request => request.Start).ThenBy(request => request.VacationId).ToList());

        var results = new List<EmployeeResult>();
        foreach (var employeeGroup in items.GroupBy(item => item.EmployeeId).OrderBy(group => group.Key))
        {
            var employeeId = employeeGroup.Key;
            var employee = employeeMap.GetValueOrDefault(employeeId);
            var confidence = employee?.Confidence ?? VacationOpeningConfidence.Media;
            var blocked = string.Equals(confidence, VacationOpeningConfidence.Baja, StringComparison.OrdinalIgnoreCase);
            var normalItems = employeeGroup.Where(item => !item.IsSuspense).ToList();
            var suspense = employeeGroup.Where(item => item.IsSuspense).Sum(item => item.Suspense);
            var vinculo = normalItems.Select(item => item.VinculoLaboralId).FirstOrDefault()
                          ?? employeeGroup.Select(item => item.VinculoLaboralId).FirstOrDefault()
                          ?? string.Empty;

            var periodRows = normalItems.Select(item => BuildPeriod(item, employee?.HireDate, cutoff,
                acVnProtectedPeriods.Contains((employeeId, item.Period)), blocked)).ToList();
            var beforeTotal = normalItems.Sum(item => item.Neto);
            var beforeAvailable = beforeTotal - suspense - normalItems.Sum(item => item.ReservasAprobadas);

            var working = periodRows
                .Select(row => new VacationLedgerAccountRow(
                    employeeId,
                    vinculo,
                    row.Period,
                    row.BagType,
                    row.BeforeDerechos,
                    row.Truncas,
                    row.GoceMacro,
                    row.Compensaciones,
                    0m,
                    row.BasePending,
                    0m,
                    row.BasePending,
                    0m))
                .ToList();

            var requestResults = new List<RequestResult>();
            var unallocated = 0m;
            if (!blocked)
            {
                foreach (var request in requestMap.GetValueOrDefault(employeeId, []))
                {
                    var allocations = VacationLedgerAccounts.AllocateFifoInPlace(
                        working, employeeId, vinculo, request.DaysGoce);
                    var allocated = allocations.Sum(allocation => allocation.Days);
                    var missing = Math.Max(0m, request.DaysGoce - allocated);
                    unallocated += missing;
                    requestResults.Add(new RequestResult(
                        request.VacationId,
                        request.Start,
                        request.DaysGoce,
                        allocations,
                        missing));
                }
            }

            var afterByPeriod = working.ToDictionary(
                row => row.Period,
                row => row,
                StringComparer.OrdinalIgnoreCase);
            var periodResults = periodRows
                .Select(row =>
                {
                    var after = afterByPeriod[row.Period];
                    var afterPending = after.SaldoDisponible;
                    var acVnProtected = row.AcVnProtected;
                    var acumuladas = acVnProtected ? Math.Max(0m, afterPending) : 0m;
                    var afterAcumuladas = acumuladas;
                    var available = afterPending - row.Reservas;
                    return new PeriodResult(
                        row.Period,
                        row.Start,
                        row.End,
                        row.MaxUseDate,
                        row.Category,
                        row.BeforePending,
                        afterPending,
                        row.BeforeDerechos,
                        row.Truncas,
                        row.Compensaciones,
                        row.Reservas,
                        row.GoceMacro,
                        row.GoceSolicitudesBefore,
                        row.GoceSolicitudesBefore - (row.BeforePending - afterPending),
                        afterAcumuladas,
                        acVnProtected,
                        available);
                })
                .ToList();

            var afterTotal = periodResults.Sum(row => row.AfterPending);
            var afterAvailable = afterTotal - suspense - periodResults.Sum(row => row.Reservas);
            results.Add(new EmployeeResult(
                employeeId,
                vinculo,
                confidence,
                blocked,
                periodResults,
                requestResults,
                suspense,
                unallocated,
                beforeTotal,
                afterTotal,
                beforeAvailable,
                afterAvailable));
        }

        return new Result(
            results,
            results.Sum(result => result.BeforeTotal),
            results.Sum(result => result.AfterTotal),
            results.Sum(result => result.BeforeAvailable),
            results.Sum(result => result.AfterAvailable),
            results.Sum(result => result.Requests.Count),
            results.Sum(result => result.Requests.Sum(request => request.Days)),
            results.Sum(result => result.Unallocated),
            results.Sum(result => result.Suspense));
    }

    private static PeriodRow BuildPeriod(
        VacationOpeningCandidateResult item,
        DateOnly? hireDate,
        DateOnly cutoff,
        bool acVnProtected,
        bool blocked)
    {
        var laborPeriod = ResolvePeriod(item.Period, hireDate, cutoff);
        var maxUse = laborPeriod?.End.AddYears(1);
        var expired = maxUse is { } max && max < cutoff;
        var category = expired
            ? acVnProtected ? VacationLedgerCategory.LegalesAcumuladas : VacationLedgerCategory.LegalesVencidas
            : VacationLedgerCategory.Legales;

        var basePending = blocked ? item.Neto : item.Neto + item.GoceSolicitudes;

        return new PeriodRow(
            item.Period,
            laborPeriod?.Start,
            laborPeriod?.End,
            maxUse,
            category,
            item.Neto,
            basePending,
            item.DerechosGenerados,
            item.TruncasGeneradas,
            item.Compensaciones,
            item.ReservasAprobadas,
            item.GoceMacro,
            item.GoceSolicitudes,
            acVnProtected);
    }

    private static VacationLaborPeriod? ResolvePeriod(string period, DateOnly? hireDate, DateOnly cutoff)
    {
        if (hireDate is not { } hire) return null;
        return VacationPeriodResolver
            .Generate(hire, cutoff, extraFuture: 2)
            .FirstOrDefault(candidate => string.Equals(candidate.Label, period, StringComparison.OrdinalIgnoreCase));
    }

    private sealed record PeriodRow(
        string Period,
        DateOnly? Start,
        DateOnly? End,
        DateOnly? MaxUseDate,
        string Category,
        decimal BeforePending,
        decimal BasePending,
        decimal BeforeDerechos,
        decimal Truncas,
        decimal Compensaciones,
        decimal Reservas,
        decimal GoceMacro,
        decimal GoceSolicitudesBefore,
        bool AcVnProtected)
    {
        public string BagType => Category;
    }
}
