using Ibr.Application.Auth;
using Ibr.Application.Ceses;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Incorpora a V2 las cuentas que solo existen como evidencia en C4. Publica asientos de apertura
/// por componente (derechos, goces, compensaciones, vencimientos, truncas, acumuladas y saldo
/// residual) sin crear derechos artificiales ni duplicar cuentas que ya tienen movimientos V2.
/// </summary>
internal static class VacationC4EvidenceIncorporation
{
    private const string EvidencePrefix = "C4Evidence:";
    private const string Actor = "Incorporación C4";
    private const string Reason = "Evidencia histórica C4";

    public static async Task<int> EnsureAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        DateTime now,
        CancellationToken cancellationToken = default,
        IImpersonationWriteGuard? writeGuard = null)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);

        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return 0;

        var ledger = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId) && row.IsCurrent)
            .ToListAsync(cancellationToken);
        if (ledger.Count == 0) return 0;

        var evidence = ledger
            .GroupBy(row => (row.EmployeeId, row.Period, Bag: VacationOpeningClassificationEvidence.ResolveBag(row, asOf)))
            .Select(group => group
                .OrderByDescending(row => row.IsCurrent)
                .ThenByDescending(row => row.CalculatedAt)
                .First())
            .Where(row => !VacationLedgerProjector.IsEmpty(row))
            .ToList();
        if (evidence.Count == 0) return 0;

        var movements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);
        var movementIds = movements.Select(movement => movement.Id).ToArray();
        var allocations = movementIds.Length == 0
            ? []
            : await db.VacationRequestAssignments
                .AsNoTracking()
                .Where(assignment => movementIds.Contains(assignment.MovementId))
                .Select(assignment => new VacationMovementAllocation(
                    assignment.MovementId,
                    assignment.Bag,
                    assignment.Period,
                    assignment.Days))
                .ToListAsync(cancellationToken);

        var enrichedEntries = VacationOpeningClassificationEvidence.EnrichEntries(movements, ledger, asOf);
        var enrichedAllocations = VacationOpeningClassificationEvidence.EnrichAllocations(
            allocations, movements, ledger, asOf);

        var represented = new HashSet<(int EmployeeId, string Period, string Bag)>();
        foreach (var entry in enrichedEntries)
        {
            if (entry.EmployeeId <= 0 || string.IsNullOrWhiteSpace(entry.Period)) continue;
            if (Category(entry.ClassificationBag ?? entry.Bag) is not { } bag) continue;
            represented.Add((entry.EmployeeId, entry.Period, bag));
        }

        foreach (var allocation in enrichedAllocations)
        {
            if (string.IsNullOrWhiteSpace(allocation.Period)) continue;
            if (Category(allocation.Bag) is not { } bag) continue;
            var movement = movements.FirstOrDefault(item => item.Id == allocation.MovementId);
            if (movement is null || movement.EmployeeId <= 0) continue;
            represented.Add((movement.EmployeeId, allocation.Period, bag));
        }

        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.EmployeeId))
            .Select(employee => new { employee.EmployeeId, employee.HireDate })
            .ToDictionaryAsync(employee => employee.EmployeeId, employee => employee.HireDate, cancellationToken);

        var existingPostingKeys = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente
                               && movement.PostingKey != null
                               && movement.PostingKey.StartsWith(EvidencePrefix))
            .Select(movement => movement.PostingKey!)
            .ToListAsync(cancellationToken);
        var existingKeys = existingPostingKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var created = 0;
        foreach (var row in evidence)
        {
            var bag = VacationOpeningClassificationEvidence.ResolveBag(row, asOf);
            var key = (row.EmployeeId, row.Period ?? string.Empty, bag);
            if (represented.Contains(key)) continue;

            var legacyNetKey = PostingKey(row, bag, "Neto");
            if (existingKeys.Contains(legacyNetKey)) continue;

            var vinculo = !string.IsNullOrWhiteSpace(row.VinculoLaboralId)
                ? row.VinculoLaboralId.Trim()
                : employees.GetValueOrDefault(row.EmployeeId) is { } hireDate
                    ? CesesClaves.VinculoLaboralId(row.EmployeeId, hireDate)
                    : $"C4:{row.EmployeeId}:{row.Period}";
            var date = row.MaxUseDate ?? row.PeriodEndDate ?? row.PeriodStartDate ?? new DateOnly(asOf.Year, 1, 1);

            var components = Components(row, bag);
            foreach (var component in components)
            {
                var postingKey = PostingKey(row, bag, component.Name);
                if (existingKeys.Contains(postingKey)) continue;

                db.VacationMovements.Add(new VacationMovement
                {
                    EmployeeId = row.EmployeeId,
                    Type = component.Type,
                    Bag = component.Bag,
                    Period = row.Period,
                    EarningPeriodId = string.IsNullOrWhiteSpace(row.EarningPeriodId) ? row.Period : row.EarningPeriodId,
                    Date = date,
                    Days = component.Days,
                    ReferenceType = VacationMovementReference.Apertura,
                    ReferenceId = row.OpeningRunId,
                    Reason = Reason,
                    State = VacationMovementState.Vigente,
                    CreatedBy = Actor,
                    CreatedAt = now,
                    EsAcumulada = component.EsAcumulada,
                    VinculoLaboralId = vinculo,
                    PostingKey = postingKey,
                    SourceSystem = VacationMovementSource.Historico,
                    SourceRecordKey = component.SourceRecordKey ?? $"{EvidencePrefix}{component.Name}",
                    OpeningRunId = row.OpeningRunId,
                    Confidence = row.Confidence,
                });

                existingKeys.Add(postingKey);
                created++;
            }

            var residual = Round(row.PendingBalance - components.Sum(component => component.Days));
            if (Math.Abs(residual) > 0.01m && !existingKeys.Contains(legacyNetKey))
            {
                db.VacationMovements.Add(new VacationMovement
                {
                    EmployeeId = row.EmployeeId,
                    Type = VacationMovementType.Ajuste,
                    Bag = MovementBag(bag),
                    Period = row.Period,
                    EarningPeriodId = string.IsNullOrWhiteSpace(row.EarningPeriodId) ? row.Period : row.EarningPeriodId,
                    Date = date,
                    Days = residual,
                    ReferenceType = VacationMovementReference.Apertura,
                    ReferenceId = row.OpeningRunId,
                    Reason = Reason,
                    State = VacationMovementState.Vigente,
                    CreatedBy = Actor,
                    CreatedAt = now,
                    VinculoLaboralId = vinculo,
                    PostingKey = legacyNetKey,
                    SourceSystem = VacationMovementSource.Historico,
                    SourceRecordKey = $"{EvidencePrefix}Neto",
                    OpeningRunId = row.OpeningRunId,
                    Confidence = row.Confidence,
                });

                existingKeys.Add(legacyNetKey);
                created++;
            }

            represented.Add(key);
        }

        if (created > 0) await db.SaveChangesAsync(cancellationToken);
        return created;
    }

    private static IReadOnlyList<EvidenceComponent> Components(VacationLedgerFinal row, string bag)
    {
        var components = new List<EvidenceComponent>();
        var baseBag = MovementBag(bag);

        if (row.EarnedDays != 0m)
            components.Add(new EvidenceComponent("Ganadas", VacationMovementType.Devengo, baseBag, row.EarnedDays, false));

        if (row.TruncatedDays != 0m)
            components.Add(new EvidenceComponent("Truncas", VacationMovementType.Truncas,
                VacationMovementBag.Truncas, row.TruncatedDays, false));

        var advanced = Math.Min(Math.Max(0m, row.AdvancedDays), Math.Max(0m, row.TakenDays));
        var regularTaken = Math.Max(0m, row.TakenDays) - advanced;
        if (regularTaken != 0m)
            components.Add(new EvidenceComponent("Tomadas", VacationMovementType.Ajuste,
                baseBag, -regularTaken, false, VacationOpeningComponent.Goce));
        if (advanced != 0m)
            components.Add(new EvidenceComponent("Adelantadas", VacationMovementType.Ajuste,
                VacationMovementBag.Adelantadas, -advanced, false, VacationOpeningComponent.Goce));

        if (row.CompensatedDays != 0m)
            components.Add(new EvidenceComponent("Compensadas", VacationMovementType.Ajuste,
                baseBag, -row.CompensatedDays, false, VacationOpeningComponent.Compensaciones));

        if (bag == VacationLedgerCategory.Legales && row.ExpiredDays != 0m)
            components.Add(new EvidenceComponent("Vencidas", VacationMovementType.Vencimiento,
                VacationMovementBag.Legales, -row.ExpiredDays, false));

        if (bag == VacationLedgerCategory.LegalesVencidas && row.AccumulatedDays != 0m)
            components.Add(new EvidenceComponent("Acumuladas", VacationMovementType.Vencimiento,
                VacationMovementBag.LegalesVencidas, row.AccumulatedDays, true));

        return components;
    }

    private static string PostingKey(VacationLedgerFinal row, string bag, string component) =>
        $"{EvidencePrefix}{row.EmployeeId}:{row.Period}:{bag}:{component}";

    private static string? Category(string? bag)
    {
        if (string.IsNullOrWhiteSpace(bag)) return null;
        var normalized = bag.Trim();
        if (normalized == VacationMovementBag.Adelantada) normalized = VacationMovementBag.Adelantadas;

        if (normalized == VacationMovementBag.Legales
            || normalized == VacationMovementBag.Truncas
            || normalized == VacationMovementBag.Adelantadas)
            return VacationLedgerCategory.Legales;
        if (normalized == VacationMovementBag.LegalesVencidas
            || normalized == VacationMovementBag.LegalesVencidasAcumuladas)
            return VacationLedgerCategory.LegalesVencidas;
        if (normalized == VacationMovementBag.Acumuladas
            || normalized == VacationLedgerCategory.LegalesAcumuladas)
            return VacationLedgerCategory.LegalesAcumuladas;

        return normalized;
    }

    private static string MovementBag(string category) => category switch
    {
        VacationLedgerCategory.LegalesVencidas => VacationMovementBag.LegalesVencidas,
        VacationLedgerCategory.LegalesAcumuladas => VacationMovementBag.Acumuladas,
        _ => VacationMovementBag.Legales,
    };

    private static decimal Round(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private sealed record EvidenceComponent(
        string Name,
        string Type,
        string Bag,
        decimal Days,
        bool EsAcumulada,
        string? SourceRecordKey = null);
}
