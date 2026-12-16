using Ibr.Application.Ceses;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Incorpora al Ledger oficial V2 a un colaborador activo que todavía no tiene movimientos
/// para su vínculo actual. Solo publica devengos respaldados por <c>earned_vacations</c> de Buk;
/// no crea derechos cuando no hay evidencia y es idempotente por <c>PostingKey</c>.
/// </summary>
internal static class VacationEmployeeLedgerOnboarding
{
    private const string Actor = "Sincronización Buk";
    private const string SourceRecordPrefix = "BukOnboarding:";

    public static async Task<VacationEmployeeLedgerOnboardingResult> ApplyAsync(
        IbrDbContext db,
        IVacationMovementService movementService,
        int employeeId,
        IReadOnlyList<BukEarnedVacation> evidence,
        DateOnly today,
        DateTime now,
        CancellationToken cancellationToken = default)
    {
        await VacationSystemWriteGuard.Instance.EnsureCanWriteAsync(cancellationToken);

        var employee = await db.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == employeeId, cancellationToken);
        if (employee is null || employee.HireDate is null)
            return VacationEmployeeLedgerOnboardingResult.Skipped("Sin fecha de ingreso");

        var hireDate = employee.HireDate.Value;
        if (hireDate > today)
            return VacationEmployeeLedgerOnboardingResult.Skipped("Ingreso futuro");

        if (await VacationOpeningReviewPolicy.HasPendingReviewAsync(db, employeeId, cancellationToken: cancellationToken))
            return VacationEmployeeLedgerOnboardingResult.Skipped("Incidencia contable concreta en revisión");

        var vinculo = CesesClaves.VinculoLaboralId(employeeId, hireDate);
        var movements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);
        var current = movements
            .Where(movement => SameVinculo(movement.VinculoLaboralId, vinculo))
            .ToList();

        // La apertura promocionada y cualquier Ledger ajeno mandan: no se reescriben.
        if (current.Count > 0 && current.Any(movement => !IsOnboardingMovement(movement)))
            return VacationEmployeeLedgerOnboardingResult.Skipped("Ya tiene Ledger para el vínculo");

        var hasPeriods = await db.EmployeePeriods
            .AsNoTracking()
            .AnyAsync(period => period.EmployeeId == employeeId, cancellationToken);
        var hasOtherVinculo = movements.Any(movement =>
            !SameVinculo(movement.VinculoLaboralId, vinculo));

        var kind = !movements.Any() && !hasPeriods
            ? "NuevoIngreso"
            : hasOtherVinculo || hasPeriods
                ? "Reingreso"
                : "ExistenteSinLedger";

        var firstPeriod = VacationPeriodResolver.Resolve(hireDate, hireDate)
            ?? throw new InvalidOperationException(
                $"No se pudo resolver el primer período de {hireDate:yyyy-MM-dd}.");
        var definitions = await db.VacationDefinitions
            .AsNoTracking()
            .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);

        var rows = BuildEvidenceRows(evidence, hireDate, today, definitions);
        if (rows.Count == 0)
            return VacationEmployeeLedgerOnboardingResult.Skipped(
                "Sin evidencia earned_vacations válida para el vínculo actual");

        var periodsToCreate = rows
            .Select(row => row.Period)
            .Append(firstPeriod.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var created = 0;
        var warnings = new List<string>();

        foreach (var row in rows)
        {
            var recordKey = $"{SourceRecordPrefix}{row.DefinitionId}:{row.Start:yyyy-MM-dd}:" +
                            $"{row.Proportional}:{row.Compensated}";
            var postingKey = $"{SourceRecordPrefix}{employeeId}:{row.Period}:{recordKey}";

            if (row.Compensated && !string.Equals(row.Bag, VacationMovementBag.Legales, StringComparison.Ordinal))
            {
                warnings.Add(
                    $"{row.Period}: devengo Buk compensado en {row.Bag}; no se inventa " +
                    "una compensación fuera de la bolsa Legales.");
                continue;
            }

            try
            {
                await movementService.RegistrarDevengoAsync(
                    new VacationAccrualInput(
                        employeeId,
                        row.Days,
                        row.Bag,
                        row.Period,
                        row.Date,
                        ReferenceType: VacationMovementReference.Manual,
                        Reason: "Devengo Buk",
                        CreatedBy: Actor,
                        VinculoLaboralId: vinculo,
                        EarningPeriodId: row.Period,
                        PostingKey: postingKey,
                        SourceSystem: VacationMovementSource.Buk,
                        SourceRecordKey: recordKey),
                    cancellationToken);
                created++;

                if (row.Compensated)
                {
                    await movementService.RegistrarCompensacionAsync(
                        new VacationCompensationInput(
                            employeeId,
                            row.Days,
                            VacationMovementBag.Legales,
                            row.Date,
                            row.Period,
                            Reason: "Compensación Buk",
                            CreatedBy: Actor,
                            VinculoLaboralId: vinculo,
                            EarningPeriodId: row.Period,
                            PostingKey: $"{postingKey}:Compensacion",
                            SourceSystem: VacationMovementSource.Buk,
                            SourceRecordKey: recordKey),
                        cancellationToken);
                }
            }
            catch (InvalidOperationException exception)
            {
                warnings.Add($"{row.Period}: {exception.Message}");
            }
        }

        await EnsurePeriodRowsAsync(db, employeeId, periodsToCreate, hireDate, now, vinculo, cancellationToken);

        return new VacationEmployeeLedgerOnboardingResult(
            Onboarded: true,
            Kind: kind,
            VinculoLaboralId: vinculo,
            PeriodsCreated: periodsToCreate.Count,
            MovementsCreated: created,
            Warnings: warnings);
    }

    private static List<EvidenceRow> BuildEvidenceRows(
        IReadOnlyList<BukEarnedVacation> evidence,
        DateOnly hireDate,
        DateOnly today,
        IReadOnlyDictionary<int, VacationDefinition> definitions)
    {
        var rows = new List<EvidenceRow>();
        foreach (var item in evidence)
        {
            if (!DateOnly.TryParse(item.PeriodStartDate, out var start)) continue;
            if (start < hireDate || start > today) continue;
            if (item.EarnedDays <= 0m) continue;

            var bagKind = BukDefinitionBag.Of(
                item.VacationDefinitionId,
                item.Proportional == true,
                item.VacationDefinitionId is { } id ? definitions.GetValueOrDefault(id) : null);

            var bag = bagKind switch
            {
                BukDefinitionBag.Truncas => VacationMovementBag.Truncas,
                BukDefinitionBag.Vencidas => VacationMovementBag.LegalesVencidas,
                _ => VacationMovementBag.Legales,
            };

            var period = VacationPeriodResolver.Resolve(start, hireDate);
            if (period is null) continue;

            var earnedAt = DateOnly.TryParse(item.EarnedAt, out var earned) ? earned : start;
            rows.Add(new EvidenceRow(
                item.VacationDefinitionId,
                start,
                period.Label,
                bag,
                item.EarnedDays,
                earnedAt,
                item.Proportional == true,
                item.Compensated == true));
        }

        return rows;
    }

    private static async Task EnsurePeriodRowsAsync(
        IbrDbContext db,
        int employeeId,
        IReadOnlySet<string> periods,
        DateOnly hireDate,
        DateTime now,
        string vinculoLaboralId,
        CancellationToken cancellationToken)
    {
        var existing = await db.LedgerFinales
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .Select(row => new { row.Period, row.BagType })
            .ToListAsync(cancellationToken);
        var existingKeys = existing
            .Select(row => (row.Period, row.BagType))
            .ToHashSet();

        var pending = db.ChangeTracker
            .Entries<VacationLedgerFinal>()
            .Where(entry => entry.State == EntityState.Added && entry.Entity.EmployeeId == employeeId)
            .Select(entry => (entry.Entity.Period, entry.Entity.BagType))
            .ToHashSet();

        foreach (var label in periods)
        {
            var start = LabelStart(label, hireDate);
            var period = VacationPeriodResolver.Resolve(start, hireDate);
            if (period is null) continue;

            if (!existingKeys.Contains((label, VacationLedgerCategory.Legales))
                && !pending.Contains((label, VacationLedgerCategory.Legales)))
            {
                db.LedgerFinales.Add(NewPeriodRow(employeeId, period, VacationLedgerCategory.Legales, now, vinculoLaboralId));
            }

            if (!existingKeys.Contains((label, VacationLedgerCategory.LegalesVencidas))
                && !pending.Contains((label, VacationLedgerCategory.LegalesVencidas)))
            {
                db.LedgerFinales.Add(NewPeriodRow(employeeId, period, VacationLedgerCategory.LegalesVencidas, now, vinculoLaboralId));
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static VacationLedgerFinal NewPeriodRow(
        int employeeId,
        VacationLaborPeriod period,
        string bagType,
        DateTime now,
        string vinculoLaboralId) =>
        new()
        {
            EmployeeId = employeeId,
            VinculoLaboralId = vinculoLaboralId,
            EarningPeriodId = period.Label,
            Period = period.Label,
            PeriodStartDate = period.Start,
            PeriodEndDate = period.End,
            MaxUseDate = period.End.AddYears(1),
            BagType = bagType,
            IsCurrent = true,
            CalculatedAt = now,
        };

    private static DateOnly LabelStart(string label, DateOnly hireDate)
    {
        var parts = label.Split('-');
        if (parts.Length == 2 && int.TryParse(parts[0], out var year))
            return new DateOnly(year, hireDate.Month, Math.Min(hireDate.Day, DateTime.DaysInMonth(year, hireDate.Month)));
        return hireDate;
    }

    private static bool IsOnboardingMovement(VacationMovement movement) =>
        movement.SourceRecordKey?.StartsWith(SourceRecordPrefix, StringComparison.Ordinal) == true;

    private static bool SameVinculo(string? left, string right) =>
        string.Equals(left?.Trim(), right, StringComparison.OrdinalIgnoreCase);

    private sealed record EvidenceRow(
        int? DefinitionId,
        DateOnly Start,
        string Period,
        string Bag,
        decimal Days,
        DateOnly Date,
        bool Proportional,
        bool Compensated);
}

internal sealed record VacationEmployeeLedgerOnboardingResult(
    bool Onboarded,
    string? Kind,
    string? VinculoLaboralId,
    int PeriodsCreated,
    int MovementsCreated,
    IReadOnlyList<string> Warnings)
{
    public static VacationEmployeeLedgerOnboardingResult Skipped(string reason) =>
        new(false, reason, null, 0, 0, []);
}
