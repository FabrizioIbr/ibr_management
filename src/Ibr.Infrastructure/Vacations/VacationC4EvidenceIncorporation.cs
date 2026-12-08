using Ibr.Application.Auth;
using Ibr.Application.Ceses;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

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
        IImpersonationWriteGuard? writeGuard = null,
        ILogger? logger = null)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);

        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return 0;

        var ledger = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId) && row.IsCurrent)
            .ToListAsync(cancellationToken);
        if (ledger.Count == 0) return 0;

        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.EmployeeId))
            .ToListAsync(cancellationToken);
        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => ids.Contains(period.EmployeeId))
            .ToListAsync(cancellationToken);
        var linksByEmployee = new Dictionary<int, IReadOnlyList<VacationLaborLink>>();
        foreach (var employee in employees)
        {
            try
            {
                linksByEmployee[employee.EmployeeId] = VacationLaborLinkResolver.Resolve(
                    employee,
                    employeePeriods.Where(period => period.EmployeeId == employee.EmployeeId));
            }
            catch
            {
                linksByEmployee[employee.EmployeeId] = [];
            }
        }

        var rawEvidence = ledger
            .GroupBy(row => (row.EmployeeId, row.Period, Bag: VacationOpeningClassificationEvidence.ResolveBag(row, asOf)))
            .Select(group => group
                .OrderByDescending(row => row.IsCurrent)
                .ThenByDescending(row => row.CalculatedAt)
                .First())
            .Where(row => !VacationLedgerProjector.IsEmpty(row))
            .ToList();

        // C4 no debe publicar períodos anuales inválidos (p. ej. "2026-2026"). No se rechazan
        // etiquetas especiales legítimas de otros regímenes: solo se valida el patrón anual
        // AAAA-(AAAA+1) y su coherencia con la fecha de inicio y el vínculo.
        var accepted = new List<VacationLedgerFinal>();
        foreach (var row in rawEvidence)
        {
            if (!IsPeriodConsistent(row) || !IsVinculoConsistent(row))
            {
                logger?.LogWarning(
                    "C4: se omite evidencia del colaborador {EmployeeId} con período inconsistente {Period} " +
                    "(vínculo {Vinculo}, inicio {Start}, fin {End}). No se contabiliza.",
                    row.EmployeeId, row.Period, row.VinculoLaboralId, row.PeriodStartDate, row.PeriodEndDate);
                continue;
            }

            accepted.Add(row);
        }

        // Si dos períodos distintos comparten exactamente las mismas fechas, se conserva el que
        // tiene la etiqueta anual canónica y el otro queda como observación (no se duplican truncas).
        var skipped = new HashSet<(int EmployeeId, string Period)>();
        foreach (var group in accepted
                     .Where(row => row.PeriodStartDate is not null && row.PeriodEndDate is not null)
                     .GroupBy(row => (row.EmployeeId, row.PeriodStartDate, row.PeriodEndDate)))
        {
            var distinctPeriods = group
                .Select(row => (row.Period ?? string.Empty).Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (distinctPeriods.Count <= 1) continue;

            var preferred = group
                .OrderByDescending(IsCanonicalAnnual)
                .ThenByDescending(row => row.Period, StringComparer.OrdinalIgnoreCase)
                .First();

            foreach (var row in group.Where(row => !SamePeriod(row.Period, preferred.Period)))
            {
                skipped.Add((row.EmployeeId, (row.Period ?? string.Empty).Trim()));
                logger?.LogWarning(
                    "C4: el período {Period} del colaborador {EmployeeId} duplica las fechas del período " +
                    "{Preferred} y se omite para no duplicar truncas.",
                    row.Period, row.EmployeeId, preferred.Period);
            }
        }

        var evidence = accepted
            .Where(row => !skipped.Contains((row.EmployeeId, (row.Period ?? string.Empty).Trim())))
            .ToList();
        if (evidence.Count == 0) return 0;

        var movements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);
        var allocations = (await VacationEffectiveAssignments
                .LoadAsync(db, ids, cancellationToken))
            .ToAllocations();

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

            var vinculo = ResolveEvidenceVinculo(
                row, linksByEmployee.GetValueOrDefault(row.EmployeeId) ?? []);
            if (vinculo is null)
            {
                logger?.LogWarning(
                    "C4: la evidencia del colaborador {EmployeeId} para el período {Period} no tiene " +
                    "vínculo inequívoco (inicio {Start}). Se omite para no imputarla a la contratación actual.",
                    row.EmployeeId, row.Period, row.PeriodStartDate);
                continue;
            }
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
            if (residual != 0m && !existingKeys.Contains(legacyNetKey))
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

    /// <summary>
    /// Resuelve el vínculo de una evidencia C4. Un vínculo explícito manda. Si falta, se busca por
    /// las fechas del período (o por el año de la etiqueta anual) entre los vínculos del empleado.
    /// Nunca se asigna por defecto la contratación actual: si es ambiguo, devuelve null.
    /// </summary>
    private static string? ResolveEvidenceVinculo(
        VacationLedgerFinal row,
        IReadOnlyList<VacationLaborLink> links)
    {
        if (!string.IsNullOrWhiteSpace(row.VinculoLaboralId))
            return row.VinculoLaboralId.Trim();

        if (links.Count == 0) return null;

        DateOnly? probe = row.PeriodStartDate;
        if (probe is null
            && TryParseAnnualLabel((row.Period ?? string.Empty).Trim(), out var startYear, out _))
        {
            probe = new DateOnly(startYear, 1, 1);
        }

        if (probe is null) return null;

        try
        {
            return VacationLaborLinkResolver.ResolveForDate(links, probe.Value)?.VinculoLaboralId;
        }
        catch (InvalidOperationException)
        {
            // La fecha cae en más de un vínculo: evidencia ambigua, no se imputa.
            return null;
        }
    }

    /// <summary>
    /// Valida la etiqueta de período: si es anual (AAAA-AAAA) debe ser AAAA-(AAAA+1) y coincidir
    /// con la fecha de inicio. Las etiquetas especiales no anuales se aceptan sin rechazo masivo.
    /// </summary>
    private static bool IsPeriodConsistent(VacationLedgerFinal row)
    {
        var period = row.Period?.Trim();
        if (string.IsNullOrWhiteSpace(period)) return true;
        if (!TryParseAnnualLabel(period, out var startYear, out var endYear)) return true;
        if (endYear != startYear + 1) return false;
        return row.PeriodStartDate is not { } start || start.Year == startYear;
    }

    private static bool TryParseAnnualLabel(string period, out int startYear, out int endYear)
    {
        startYear = 0;
        endYear = 0;
        var parts = period.Split('-');
        return parts.Length == 2
               && parts[0].Length == 4
               && parts[1].Length == 4
               && int.TryParse(parts[0], out startYear)
               && int.TryParse(parts[1], out endYear);
    }

    /// <summary>Etiqueta anual preferida: AAAA-(AAAA+1) coherente con la fecha de inicio.</summary>
    private static bool IsCanonicalAnnual(VacationLedgerFinal row)
    {
        var period = row.Period?.Trim();
        if (string.IsNullOrWhiteSpace(period)) return false;
        if (!TryParseAnnualLabel(period, out var startYear, out var endYear)) return false;
        if (endYear != startYear + 1) return false;
        return row.PeriodStartDate is not { } start || start.Year == startYear;
    }

    /// <summary>El vínculo, cuando está presente, debe apuntar al mismo EmployeeID de la fila.</summary>
    private static bool IsVinculoConsistent(VacationLedgerFinal row)
    {
        var vinculo = row.VinculoLaboralId?.Trim();
        if (string.IsNullOrWhiteSpace(vinculo)) return true;
        if (!vinculo.StartsWith("BUK:", StringComparison.OrdinalIgnoreCase)) return true;

        var parts = vinculo.Split(':');
        return parts.Length < 2
               || !int.TryParse(parts[1], out var employeeId)
               || employeeId == row.EmployeeId;
    }

    private static bool SamePeriod(string? left, string? right) =>
        string.Equals(
            (left ?? string.Empty).Trim(),
            (right ?? string.Empty).Trim(),
            StringComparison.OrdinalIgnoreCase);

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
        decimal.Round(value, 4, MidpointRounding.AwayFromZero);

    private sealed record EvidenceComponent(
        string Name,
        string Type,
        string Bag,
        decimal Days,
        bool EsAcumulada,
        string? SourceRecordKey = null);
}
