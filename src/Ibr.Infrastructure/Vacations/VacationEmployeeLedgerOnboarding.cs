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
            return VacationEmployeeLedgerOnboardingResult.Skipped("Sin fecha de ingreso", VacationEmployeeOnboardingOutcome.SinEvidenciaValida);

        var hireDate = employee.HireDate.Value;
        if (hireDate > today)
            return VacationEmployeeLedgerOnboardingResult.Skipped("Ingreso futuro", VacationEmployeeOnboardingOutcome.SinEvidenciaValida);

        if (await VacationOpeningReviewPolicy.HasPendingReviewAsync(db, employeeId, cancellationToken: cancellationToken))
            return VacationEmployeeLedgerOnboardingResult.Skipped(
                "Incidencia contable concreta en revisión", VacationEmployeeOnboardingOutcome.RequiereRevision);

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
            return VacationEmployeeLedgerOnboardingResult.Skipped(
                "Ya tiene Ledger para el vínculo", VacationEmployeeOnboardingOutcome.YaIncorporado);

        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => period.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);
        var hasPeriods = employeePeriods.Count > 0;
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

        var build = BuildEvidenceRows(evidence, employee, hireDate, today, definitions, employeePeriods);
        if (build.IdentityFailureReason is not null)
            return VacationEmployeeLedgerOnboardingResult.Skipped(
                $"No se pudo validar el vínculo actual para normalizar el período: {build.IdentityFailureReason}",
                VacationEmployeeOnboardingOutcome.RequiereRevision);

        if (build.Rows.Count == 0)
        {
            if (build.MismatchReasons.Count > 0)
                return VacationEmployeeLedgerOnboardingResult.Skipped(
                    "Sin evidencia earned_vacations válida para el vínculo actual (incompatibilidad de período): " +
                    string.Join("; ", build.MismatchReasons.Distinct(StringComparer.Ordinal)),
                    VacationEmployeeOnboardingOutcome.IncompatibilidadPeriodo);

            return VacationEmployeeLedgerOnboardingResult.Skipped(
                "Sin evidencia earned_vacations válida para el vínculo actual",
                VacationEmployeeOnboardingOutcome.SinEvidenciaValida);
        }

        var periodsToCreate = build.Rows
            .Select(row => row.Period)
            .Append(firstPeriod.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var created = 0;
        var warnings = new List<string>(build.MismatchReasons);

        foreach (var row in build.Rows)
        {
            var recordKey = $"{SourceRecordPrefix}{row.DefinitionId}:{row.OriginalStart:yyyy-MM-dd}:" +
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

        var normalizationDetail = build.NormalizationDetails.Count == 0
            ? null
            : string.Join(" ", build.NormalizationDetails);
        return new VacationEmployeeLedgerOnboardingResult(
            Onboarded: true,
            Kind: kind,
            VinculoLaboralId: vinculo,
            PeriodsCreated: periodsToCreate.Count,
            MovementsCreated: created,
            Warnings: warnings,
            Outcome: VacationEmployeeOnboardingOutcome.AperturaGenerada,
            Reason: null,
            NormalizationDetail: normalizationDetail);
    }

    private static EvidenceBuildOutcome BuildEvidenceRows(
        IReadOnlyList<BukEarnedVacation> evidence,
        Employee employee,
        DateOnly hireDate,
        DateOnly today,
        IReadOnlyDictionary<int, VacationDefinition> definitions,
        IReadOnlyList<EmployeePeriod> employeePeriods)
    {
        var rows = new List<EvidenceRow>();
        var mismatchReasons = new List<string>();
        var normalizationDetails = new List<string>();
        string? identityFailure = null;
        IReadOnlyList<VacationLaborLink>? links = null;
        var linksResolved = false;
        var expectedVinculo = CesesClaves.VinculoLaboralId(employee.EmployeeId, hireDate);

        bool EnsureCurrentLink()
        {
            if (linksResolved) return identityFailure is null;
            linksResolved = true;
            try
            {
                links = VacationLaborLinkResolver.Resolve(employee, employeePeriods);
            }
            catch (InvalidOperationException exception)
            {
                identityFailure = exception.Message;
                return false;
            }

            var current = VacationLaborLinkResolver.Current(links);
            if (current is null
                || !current.IsCurrent
                || current.HireDate != hireDate
                || !string.Equals(current.VinculoLaboralId, expectedVinculo, StringComparison.OrdinalIgnoreCase))
            {
                identityFailure =
                    $"El vínculo vigente no coincide con HireDate {hireDate:yyyy-MM-dd} y clave {expectedVinculo}.";
                return false;
            }

            return true;
        }

        foreach (var item in evidence)
        {
            if (!DateOnly.TryParse(item.PeriodStartDate, out var start))
            {
                mismatchReasons.Add($"PeriodStartDate inválido '{item.PeriodStartDate}'");
                continue;
            }
            if (item.EarnedDays <= 0m) continue;

            var normalized = false;
            var effectiveStart = start;
            if (start < hireDate)
            {
                var canNormalize = start == hireDate.AddYears(-1)
                                   && item.Proportional == true
                                   && item.Compensated != true;
                if (!canNormalize)
                {
                    mismatchReasons.Add(
                        $"PeriodStartDate {start:yyyy-MM-dd} anterior a HireDate {hireDate:yyyy-MM-dd}");
                    continue;
                }

                if (!EnsureCurrentLink() || links is null)
                    continue;

                VacationLaborLink? priorLink;
                try
                {
                    priorLink = VacationLaborLinkResolver.ResolveForDate(links, start);
                }
                catch (InvalidOperationException exception)
                {
                    identityFailure ??= exception.Message;
                    continue;
                }

                if (priorLink is not null)
                {
                    mismatchReasons.Add(
                        $"PeriodStartDate {start:yyyy-MM-dd} corresponde al vínculo anterior " +
                        $"{priorLink.VinculoLaboralId}, no al vínculo actual {expectedVinculo}; no se normaliza.");
                    continue;
                }

                effectiveStart = hireDate;
                normalized = true;
                normalizationDetails.Add(
                    $"PeriodStartDate {start:yyyy-MM-dd} normalizado a {hireDate:yyyy-MM-dd} para el vínculo actual " +
                    $"{expectedVinculo} (truncas proporcionales con desfase exacto de un año; evidencia original Buk conservada).");
            }
            else if (start > today)
            {
                mismatchReasons.Add(
                    $"PeriodStartDate {start:yyyy-MM-dd} posterior a hoy {today:yyyy-MM-dd}");
                continue;
            }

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

            var period = VacationPeriodResolver.Resolve(effectiveStart, hireDate);
            if (period is null)
            {
                mismatchReasons.Add($"No se pudo resolver el período para {effectiveStart:yyyy-MM-dd}");
                continue;
            }

            var earnedAt = DateOnly.TryParse(item.EarnedAt, out var earned)
                ? earned
                : (normalized ? effectiveStart : start);
            if (normalized && earnedAt < hireDate)
                earnedAt = effectiveStart;

            rows.Add(new EvidenceRow(
                item.VacationDefinitionId,
                effectiveStart,
                start,
                period.Label,
                bag,
                item.EarnedDays,
                earnedAt,
                item.Proportional == true,
                item.Compensated == true));
        }

        return new EvidenceBuildOutcome(rows, normalizationDetails, mismatchReasons, identityFailure);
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
        DateOnly OriginalStart,
        string Period,
        string Bag,
        decimal Days,
        DateOnly Date,
        bool Proportional,
        bool Compensated);

    private sealed record EvidenceBuildOutcome(
        List<EvidenceRow> Rows,
        List<string> NormalizationDetails,
        List<string> MismatchReasons,
        string? IdentityFailureReason);
}

internal static class VacationEmployeeOnboardingOutcome
{
    public const string AperturaGenerada = "Apertura generada";
    public const string YaIncorporado = "Colaborador ya incorporado";
    public const string SinEvidenciaValida = "Sin evidencia válida";
    public const string IncompatibilidadPeriodo = "Incompatibilidad de período";
    public const string RequiereRevision = "Requiere revisión";
}

internal sealed record VacationEmployeeLedgerOnboardingResult(
    bool Onboarded,
    string? Kind,
    string? VinculoLaboralId,
    int PeriodsCreated,
    int MovementsCreated,
    IReadOnlyList<string> Warnings,
    string Outcome = VacationEmployeeOnboardingOutcome.SinEvidenciaValida,
    string? Reason = null,
    string? NormalizationDetail = null)
{
    public static VacationEmployeeLedgerOnboardingResult Skipped(
        string reason,
        string outcome = VacationEmployeeOnboardingOutcome.SinEvidenciaValida) =>
        new(false, reason, null, 0, 0, [], outcome, reason);
}
