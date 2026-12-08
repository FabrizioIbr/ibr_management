using System.Data;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ibr.Infrastructure.Vacations;

/// <summary>Resultado explícito de sincronización; los colaboradores bloqueados nunca se escriben.</summary>
public sealed record VacationLedgerProjectionSyncResult(
    int Inserted,
    int Updated,
    int Unchanged,
    IReadOnlyDictionary<int, string> BlockedEmployees);

/// <summary>Fila del informe global de solo lectura.</summary>
public sealed record VacationLedgerReprojectionDifference(
    int EmployeeId,
    string Period,
    string BagType,
    string Status,
    IReadOnlyList<string> ChangedFields);

public sealed record VacationLedgerReprojectionDryRun(
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<VacationLedgerReprojectionDifference> Differences,
    IReadOnlyDictionary<int, string> BlockedEmployees);

/// <summary>
/// Mantiene LedgerFinal como espejo de la proyección oficial V2. Los movimientos vigentes y las
/// asignaciones efectivas (incluidos reversos) se leen mediante OfficialV2PlanningLedgerReader.
/// </summary>
internal static class VacationOfficialLedgerProjection
{
    public static async Task<VacationLedgerProjectionSyncResult> SynchronizeAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        TimeProvider clock,
        CancellationToken cancellationToken = default,
        bool throwOnBlocked = false)
    {
        await VacationSystemWriteGuard.Instance.EnsureCanWriteAsync(cancellationToken);
        var ids = employeeIds.Where(id => id > 0).Distinct().Order().ToArray();
        var blocked = new Dictionary<int, string>();
        var inserted = 0;
        var updated = 0;
        var unchanged = 0;

        foreach (var employeeId in ids)
        {
            EmployeeSyncOutcome one;
            if (db.Database.CurrentTransaction is not null)
            {
                one = await SynchronizeEmployeeAsync(db, employeeId, asOf, clock, cancellationToken);
                if (one.BlockReason is null)
                    await db.SaveChangesAsync(cancellationToken);
            }
            else
            {
                one = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await using var transaction = await db.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable, cancellationToken);
                    var attempt = await SynchronizeEmployeeAsync(db, employeeId, asOf, clock, cancellationToken);
                    if (attempt.BlockReason is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return attempt;
                    }
                    await db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return attempt;
                });
            }

            if (one.BlockReason is not null) blocked[employeeId] = one.BlockReason;
            else
            {
                inserted += one.Inserted;
                updated += one.Updated;
                unchanged += one.Unchanged;
            }
        }

        if (throwOnBlocked && ids.Length == 1 && blocked.TryGetValue(ids[0], out var blockReason))
            throw new InvalidOperationException($"Reproyección bloqueada para EmployeeID {ids[0]}: {blockReason}");

        return new VacationLedgerProjectionSyncResult(inserted, updated, unchanged, blocked);
    }

    internal static async Task<VacationLedgerReprojectionDryRun> DryRunAsync(
        IbrDbContext db,
        DateOnly asOf,
        TimeProvider clock,
        CancellationToken cancellationToken = default)
    {
        var employeeIds = await db.LedgerFinales.AsNoTracking().Select(row => row.EmployeeId)
            .Union(db.VacationMovements.AsNoTracking().Select(row => row.EmployeeId))
            .Where(id => id > 0).Distinct().Order().ToListAsync(cancellationToken);
        var snapshot = await new OfficialV2PlanningLedgerReader(clock).LoadAsync(
            db, employeeIds, asOf, cancellationToken);
        var blocked = snapshot.BlockedEmployees.ToDictionary(id => id, _ => "Lectura oficial incompleta o identidad ambigua.");
        var rows = snapshot.Rows.Where(row => row.IsCurrent && !blocked.ContainsKey(row.EmployeeId)).ToList();
        foreach (var group in rows.GroupBy(Key).Where(group => group.Count() > 1))
            blocked[group.Key.EmployeeId] = "La proyección contiene claves empleado/período/bolsa duplicadas.";

        var current = await db.LedgerFinales.AsNoTracking().Where(row => row.IsCurrent).ToListAsync(cancellationToken);
        var differences = new List<VacationLedgerReprojectionDifference>();
        foreach (var duplicate in current.GroupBy(Key).Where(group => group.Count() > 1))
            blocked.TryAdd(duplicate.Key.EmployeeId, "Hay claves contables vigentes duplicadas en LedgerFinal.");
        foreach (var employeeId in employeeIds.Where(id => !blocked.ContainsKey(id)))
        {
            var expected = rows.Where(row => row.EmployeeId == employeeId).ToList();
            var existing = current.Where(row => row.EmployeeId == employeeId).ToList();
            foreach (var source in expected)
            {
                var target = existing.FirstOrDefault(row => Key(row) == Key(source));
                var key = Key(source);
                if (target is null)
                {
                    differences.Add(new(employeeId, key.Period, key.BagType, "Insertar", ["Fila vigente ausente"]));
                    continue;
                }
                var fields = ChangedFields(target, source);
                if (fields.Count != 0)
                    differences.Add(new(employeeId, key.Period, key.BagType, "Actualizar", fields));
            }

            var expectedKeys = expected.Select(Key).ToHashSet();
            foreach (var row in existing.Where(row => !expectedKeys.Contains(Key(row))))
                differences.Add(new(employeeId, row.Period, row.BagType, "Conservar sin retiro", []));
        }

        return new VacationLedgerReprojectionDryRun(clock.GetUtcNow(), differences, blocked);
    }

    private static async Task<EmployeeSyncOutcome> SynchronizeEmployeeAsync(
        IbrDbContext db, int employeeId, DateOnly asOf, TimeProvider clock, CancellationToken cancellationToken)
    {
        var snapshot = await new OfficialV2PlanningLedgerReader(clock).LoadAsync(db, [employeeId], asOf, cancellationToken);
        if (snapshot.BlockedEmployees.Contains(employeeId))
            return EmployeeSyncOutcome.Block("El lector oficial reportó evidencia incompleta, identidad ambigua o baja confianza.");

        var projected = snapshot.Rows.Where(row => row.EmployeeId == employeeId && row.IsCurrent).ToList();
        if (projected.GroupBy(Key).Any(group => group.Count() > 1))
            return EmployeeSyncOutcome.Block("Claves empleado/período/bolsa duplicadas en la proyección.");
        if (projected.Any(row => !IsValidIdentity(row)))
            return EmployeeSyncOutcome.Block("Una fila proyectada carece de identidad laboral o período de devengo inequívoco.");

        var conventions = (await db.VacationMovements.AsNoTracking()
                .Where(movement => movement.EmployeeId == employeeId
                                   && movement.State == VacationMovementState.Vigente
                                   && movement.Type == VacationMovementType.Vencimiento
                                   && movement.ReferenceType == "Convenio")
                .GroupBy(movement => movement.Period)
                .Select(group => new { Period = group.Key, Days = group.Sum(item => item.Days) })
                .ToListAsync(cancellationToken))
            .Where(group => group.Days > 0m).Select(group => group.Period).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var current = await db.LedgerFinales.Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .ToListAsync(cancellationToken);
        // Retry de execution strategy: conserva entidades nuevas pendientes de un intento cuya
        // transacción se revirtió, evitando añadirlas por segunda vez al ChangeTracker.
        current.AddRange(db.LedgerFinales.Local.Where(row => row.EmployeeId == employeeId && row.IsCurrent
            && db.Entry(row).State == EntityState.Added && !current.Contains(row)));
        var duplicateCurrent = current.GroupBy(Key).FirstOrDefault(group => group.Count() > 1);
        if (duplicateCurrent is not null)
            return EmployeeSyncOutcome.Block("Existen varias filas LedgerFinal vigentes para una misma clave contable.");

        var byKey = current.ToDictionary(Key);
        var identityConflict = projected.FirstOrDefault(source =>
            byKey.TryGetValue(Key(source), out var target) && !IdentityMatches(target, source));
        if (identityConflict is not null)
            return EmployeeSyncOutcome.Block($"La identidad del período {identityConflict.Period} no coincide con la fila vigente.");

        var legalDates = projected.Where(row => row.BagType == VacationLedgerCategory.Legales)
            .GroupBy(row => row.Period).ToDictionary(group => group.Key, group => group.First().MaxUseDate,
                StringComparer.OrdinalIgnoreCase);
        foreach (var row in current.Where(row => row.BagType == VacationLedgerCategory.Legales))
            legalDates.TryAdd(row.Period, row.MaxUseDate);
        foreach (var row in projected.Where(row => row.BagType == VacationLedgerCategory.LegalesVencidas))
        {
            var baseDate = legalDates.GetValueOrDefault(row.Period) ?? row.MaxUseDate;
            row.MaxUseDate = conventions.Contains(row.Period) ? baseDate?.AddYears(1) : baseDate;
        }

        var now = clock.UtcStamp();
        var inserted = 0;
        var updated = 0;
        var unchanged = 0;
        foreach (var source in projected)
        {
            var key = Key(source);
            if (!byKey.TryGetValue(key, out var target))
            {
                target = new VacationLedgerFinal
                {
                    EmployeeId = source.EmployeeId,
                    Period = source.Period,
                    BagType = source.BagType,
                    IsCurrent = true,
                };
                db.LedgerFinales.Add(target);
                byKey.Add(key, target);
                CopyProjection(target, source, now);
                inserted++;
                continue;
            }

            if (ChangedFields(target, source).Count == 0 && target.IsCurrent)
            {
                unchanged++;
                continue;
            }
            CopyProjection(target, source, now);
            updated++;
        }

        // Deliberadamente no se archivan filas ausentes: la ausencia en una proyección no es
        // evidencia suficiente de que un período o una bolsa hayan dejado de ser válidos.
        return new EmployeeSyncOutcome(inserted, updated, unchanged, null);
    }

    private static void CopyProjection(VacationLedgerFinal target, VacationLedgerFinal source, DateTime now)
    {
        target.PeriodStartDate = source.PeriodStartDate;
        target.PeriodEndDate = source.PeriodEndDate;
        target.MaxUseDate = source.MaxUseDate;
        target.EarnedDays = source.EarnedDays;
        target.TakenDays = source.TakenDays;
        target.CompensatedDays = source.CompensatedDays;
        target.AdvancedDays = source.AdvancedDays;
        target.ExpiredDays = source.ExpiredDays;
        target.TruncatedDays = source.TruncatedDays;
        target.AccumulatedDays = source.AccumulatedDays;
        target.PendingBalance = source.PendingBalance;
        target.ReservasAprobadas = source.ReservasAprobadas;
        target.SuspenseDays = source.SuspenseDays;
        target.VinculoLaboralId = source.VinculoLaboralId ?? target.VinculoLaboralId;
        target.EarningPeriodId = source.EarningPeriodId ?? target.EarningPeriodId;
        target.OpeningRunId ??= source.OpeningRunId;
        target.Confidence = source.Confidence ?? target.Confidence;
        target.IsCurrent = true;
        target.CalculatedAt = now;
    }

    private static bool IsValidIdentity(VacationLedgerFinal row) =>
        (string.IsNullOrWhiteSpace(row.Period) && row.SuspenseDays > 0m)
        || (!string.IsNullOrWhiteSpace(row.Period)
            && !string.IsNullOrWhiteSpace(row.VinculoLaboralId)
            && !string.IsNullOrWhiteSpace(row.EarningPeriodId));

    private static bool IdentityMatches(VacationLedgerFinal target, VacationLedgerFinal source) =>
        CompatibleIdentity(target.VinculoLaboralId, source.VinculoLaboralId)
        && CompatibleIdentity(target.EarningPeriodId, source.EarningPeriodId);

    private static bool CompatibleIdentity(string? existing, string? projected) =>
        string.IsNullOrWhiteSpace(existing)
        || string.IsNullOrWhiteSpace(projected)
        || SameText(existing, projected);

    private static bool SameText(string? left, string? right) =>
        string.Equals(left?.Trim() ?? string.Empty, right?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    private static (int EmployeeId, string Period, string BagType) Key(VacationLedgerFinal row) =>
        (row.EmployeeId, row.Period ?? string.Empty, row.BagType ?? string.Empty);

    private static IReadOnlyList<string> ChangedFields(VacationLedgerFinal target, VacationLedgerFinal source)
    {
        var changed = new List<string>();
        void Check<T>(string name, T left, T right) { if (!EqualityComparer<T>.Default.Equals(left, right)) changed.Add(name); }
        Check(nameof(target.PeriodStartDate), target.PeriodStartDate, source.PeriodStartDate);
        Check(nameof(target.PeriodEndDate), target.PeriodEndDate, source.PeriodEndDate);
        Check(nameof(target.MaxUseDate), target.MaxUseDate, source.MaxUseDate);
        Check(nameof(target.EarnedDays), target.EarnedDays, source.EarnedDays);
        Check(nameof(target.TakenDays), target.TakenDays, source.TakenDays);
        Check(nameof(target.CompensatedDays), target.CompensatedDays, source.CompensatedDays);
        Check(nameof(target.AdvancedDays), target.AdvancedDays, source.AdvancedDays);
        Check(nameof(target.ExpiredDays), target.ExpiredDays, source.ExpiredDays);
        Check(nameof(target.TruncatedDays), target.TruncatedDays, source.TruncatedDays);
        Check(nameof(target.AccumulatedDays), target.AccumulatedDays, source.AccumulatedDays);
        Check(nameof(target.PendingBalance), target.PendingBalance, source.PendingBalance);
        Check(nameof(target.ReservasAprobadas), target.ReservasAprobadas, source.ReservasAprobadas);
        Check(nameof(target.SuspenseDays), target.SuspenseDays, source.SuspenseDays);
        if (source.VinculoLaboralId is not null) Check(nameof(target.VinculoLaboralId), target.VinculoLaboralId, source.VinculoLaboralId);
        if (source.EarningPeriodId is not null) Check(nameof(target.EarningPeriodId), target.EarningPeriodId, source.EarningPeriodId);
        if (source.Confidence is not null) Check(nameof(target.Confidence), target.Confidence, source.Confidence);
        return changed;
    }

    private sealed record EmployeeSyncOutcome(int Inserted, int Updated, int Unchanged, string? BlockReason)
    {
        public static EmployeeSyncOutcome Block(string reason) => new(0, 0, 0, reason);
    }
}

/// <summary>Servicio explícito de diagnóstico global; no realiza escrituras.</summary>
public sealed class VacationLedgerReprojectionDryRunService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock)
{
    public async Task<VacationLedgerReprojectionDryRun> RunAsync(
        DateOnly asOf,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await VacationOfficialLedgerProjection.DryRunAsync(db, asOf, clock, cancellationToken);
    }
}
