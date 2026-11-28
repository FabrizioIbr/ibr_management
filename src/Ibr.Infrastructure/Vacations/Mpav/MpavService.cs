using System.Collections.Concurrent;
using System.Data;
using System.Text.Json;
using Ibr.Application.Auth;
using Ibr.Application.Vacations.Mpav;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations.Mpav;

/// <summary>
/// Motor MPAV persistido. Toda escritura corre en transacción serializable y con un lock
/// en memoria por periodo para que dos cancelaciones concurrentes no creen secuencias inválidas.
/// </summary>
public sealed class MpavService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    IImpersonationWriteGuard? writeGuard = null) : IMpavService
{
    private const int TempOrderBase = 1_000_000;
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> Gates = new();
    private static readonly SemaphoreSlim ProbeGate = new(1, 1);

    public async Task<MpavPeriodView?> GetPeriodAsync(int periodId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var period = await db.MpavPeriods
            .AsNoTracking()
            .Include(candidate => candidate.Blocks)
            .FirstOrDefaultAsync(candidate => candidate.Id == periodId, cancellationToken);
        return period is null ? null : ToView(period);
    }

    public async Task<MpavPeriodView> PlanPeriodAsync(int periodId, DateOnly start, string actor, string reason, CancellationToken cancellationToken = default)
    {
        var gate = Gate(periodId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var period = await LoadPeriodAsync(db, periodId, cancellationToken);
            var config = await LoadConfigAsync(db, cancellationToken);
            var before = Snapshot(period);

            if (period.Blocks.Any(block => block.State != MpavBlockState.Cancelled))
            {
                throw new MpavDomainException("PLAN_ALREADY_EXISTS", "El periodo ya tiene bloques vivos; usa replan().");
            }

            var plan = MpavPlanner.Plan(new MpavPlanInput(
                period.TotalCents, period.UsedCents, period.ReservedCents, period.AccruedTodayCents,
                MonthsBetween(clock.GetUtcNow().UtcDateTime, period.MaxGoceDate), period.DecimalConsumed,
                ToParameters(config)));

            if (plan.IsBlocked)
            {
                throw new MpavDomainException(plan.BlockedReason!, "El plan adaptativo quedó bloqueado para este periodo.");
            }

            var cursor = start;
            var order = 1;
            foreach (var step in plan.Steps)
            {
                var calendarDays = Math.Max(1, (int)Math.Ceiling(step.DaysCents / 100m));
                var block = new MpavBlock
                {
                    PeriodId = period.Id,
                    Order = order++,
                    DaysCents = step.DaysCents,
                    State = MpavBlockState.Planned,
                    IncludesDecimal = step.IncludesDecimal,
                    Mandatory = step.Mandatory,
                    StartDate = cursor,
                    EndDate = cursor.AddDays(calendarDays - 1),
                    CreatedAt = Now(),
                    UpdatedAt = Now()
                };
                period.Blocks.Add(block);
                cursor = block.EndDate.AddDays(1);
            }

            period.Mode = plan.Mode;
            RecomputePeriod(period, config);
            period.UpdatedAt = Now();
            await SaveWithRetryAsync(db, cancellationToken);
            await AuditAsync(db, periodId, "PLAN", reason, actor, before, Snapshot(period), cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return ToView(period);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<MpavBlockView> CreateBlockAsync(
        int periodId, int daysCents, DateOnly start, DateOnly end, bool mandatory,
        string actor, string reason, CancellationToken cancellationToken = default)
    {
        if (daysCents <= 0) throw new MpavDomainException("BLOCK_INVALID_DAYS", "Los días del bloque deben ser mayores a cero.");
        if (end < start) throw new MpavDomainException("BLOCK_INVALID_RANGE", "La fecha fin no puede ser anterior al inicio.");

        var gate = Gate(periodId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var period = await LoadPeriodAsync(db, periodId, cancellationToken);
            var config = await LoadConfigAsync(db, cancellationToken);
            var before = Snapshot(period);

            if (end > period.MaxGoceDate)
            {
                throw new MpavDomainException("BLOCK_EXCEEDS_MAX_GOce", "El goce no puede superar la fecha máxima de goce.", $"{end:yyyy-MM-dd} > {period.MaxGoceDate:yyyy-MM-dd}");
            }

            var live = period.Blocks.Where(block => block.State != MpavBlockState.Cancelled).ToList();
            var r = MpavCents.Fraction(period.TotalCents);
            var fraction = MpavCents.Fraction(daysCents);

            if (r == 0 && fraction != 0)
            {
                throw new MpavDomainException("DECIMAL_NOT_ALLOWED", "El periodo no tiene decimales; no se permiten fracciones.");
            }

            if (r > 0 && !period.DecimalConsumed)
            {
                var decimalOwner = live.FirstOrDefault(block => block.IncludesDecimal);
                if (decimalOwner is null && fraction != r)
                {
                    throw new MpavDomainException("DECIMAL_PENDIENTE", $"El primer bloque debe incluir el decimal del periodo ({MpavCents.ToDays(r)} d).");
                }

                if (decimalOwner is not null && fraction != 0)
                {
                    throw new MpavDomainException("DECIMAL_YA_ASIGNADO", "El decimal del periodo ya está incluido en otro bloque.");
                }
            }

            if (live.Sum(block => block.DaysCents) + daysCents > period.TotalCents)
            {
                throw new MpavDomainException("BLOCK_EXCEEDS_TOTAL", "La suma de bloques supera el total del periodo.");
            }

            var order = live.Count == 0 ? 1 : live.Max(block => block.Order) + 1;
            var newBlock = new MpavBlock
            {
                PeriodId = period.Id,
                Order = order,
                DaysCents = daysCents,
                State = MpavBlockState.Planned,
                IncludesDecimal = r > 0 && !period.DecimalConsumed && fraction == r,
                Mandatory = mandatory,
                StartDate = start,
                EndDate = end,
                CreatedAt = Now(),
                UpdatedAt = Now()
            };
            period.Blocks.Add(newBlock);

            RecomputePeriod(period, config);
            period.UpdatedAt = Now();
            await SaveWithRetryAsync(db, cancellationToken);
            await AuditAsync(db, periodId, "CREATE_BLOCK", reason, actor, before, Snapshot(period), cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return ToView(newBlock);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<MpavCancelResult> CancelBlockAsync(
        int blockId, int? cancelDaysCents, string actor, string reason, CancellationToken cancellationToken = default)
    {
        int? periodId;
        await ProbeGate.WaitAsync(cancellationToken);
        try
        {
            await using var probe = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            periodId = await probe.MpavBlocks
                .Where(block => block.Id == blockId)
                .Select(block => (int?)block.PeriodId)
                .FirstOrDefaultAsync(cancellationToken);
        }
        finally
        {
            ProbeGate.Release();
        }

        if (periodId is null) throw new MpavDomainException("BLOCK_NOT_FOUND", "El bloque ya no existe.");
        return await CancelBlockCoreAsync(periodId.Value, blockId, cancelDaysCents, actor, reason, cancellationToken);
    }

    private async Task<MpavCancelResult> CancelBlockCoreAsync(
        int periodId, int blockId, int? cancelDaysCents, string actor, string reason, CancellationToken cancellationToken)
    {
        var gate = Gate(periodId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var period = await LoadPeriodAsync(db, periodId, cancellationToken);
            var config = await LoadConfigAsync(db, cancellationToken);
            var block = period.Blocks.FirstOrDefault(candidate => candidate.Id == blockId)
                ?? throw new MpavDomainException("BLOCK_NOT_FOUND", "El bloque ya no existe.");

            if (block.State == MpavBlockState.Taken)
            {
                throw new MpavDomainException("CANCEL_TAKEN_FORBIDDEN", "Un bloque ya gozado (TAKEN) es irreversible.");
            }

            if (block.State == MpavBlockState.Cancelled)
            {
                return new MpavCancelResult(ToView(period), blockId, 0);
            }

            if (block.Mandatory && !config.PermiteCancelarObligatorio)
            {
                throw new MpavDomainException("CANCEL_BLOCKED_BY_POLICY", "La política no permite cancelar bloques obligatorios.");
            }

            if (block.State == MpavBlockState.Approved && !config.PermiteCancelarAprobado)
            {
                throw new MpavDomainException("CANCEL_BLOCKED_BY_POLICY", "La política no permite cancelar bloques aprobados.");
            }

            var before = Snapshot(period);
            var cancelledCents = block.DaysCents;

            if (cancelDaysCents is > 0 && cancelDaysCents < block.DaysCents)
            {
                if (block.IncludesDecimal)
                {
                    throw new MpavDomainException("PARTIAL_CANCEL_DECIMAL", "No se puede cancelar parcialmente un bloque que contiene el decimal del periodo.");
                }

                block.DaysCents -= cancelDaysCents.Value;
                block.EndDate = block.StartDate.AddDays(Math.Max(1, (int)Math.Ceiling(block.DaysCents / 100m)) - 1);
                block.UpdatedAt = Now();
                RecomputePeriod(period, config);
                period.UpdatedAt = Now();
                await SaveWithRetryAsync(db, cancellationToken);
                await AuditAsync(db, periodId, "PARTIAL_CANCEL", reason, actor, before, Snapshot(period), cancellationToken);
                await tx.CommitAsync(cancellationToken);
                return new MpavCancelResult(ToView(period), blockId, cancelDaysCents.Value);
            }

            block.State = MpavBlockState.Cancelled;
            block.CancelledAt = Now();
            block.CancelReason = Trim(reason, 300);
            block.UpdatedAt = Now();
            if (block.IncludesDecimal && !period.DecimalConsumed) block.IncludesDecimal = false;

            var projected = period.Blocks
                .Where(candidate => candidate.State is MpavBlockState.Planned or MpavBlockState.PendingApproval or MpavBlockState.Approved)
                .Sum(candidate => candidate.DaysCents);
            var projectedAdvance = Math.Max(0, projected + period.UsedCents - period.AccruedTodayCents);
            if (projectedAdvance > config.MaxAdelanto * 100)
            {
                throw new MpavDomainException(
                    "CANCEL_BLOCKED_BY_ADELANTO",
                    "La cancelación dejaría un adelanto mayor al máximo permitido.",
                    $"A={MpavCents.ToDays(projectedAdvance)} > MAX={config.MaxAdelanto}");
            }

            await SaveWithRetryAsync(db, cancellationToken);
            await ReplanCoreAsync(db, period, config, actor, reason, "CANCEL_REPLAN", before, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return new MpavCancelResult(ToView(period), blockId, cancelledCents);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<MpavPeriodView> ReplanAsync(int periodId, string actor, string reason, CancellationToken cancellationToken = default)
    {
        var gate = Gate(periodId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var period = await LoadPeriodAsync(db, periodId, cancellationToken);
            var config = await LoadConfigAsync(db, cancellationToken);
            var before = Snapshot(period);
            await ReplanCoreAsync(db, period, config, actor, reason, "REPLAN", before, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return ToView(period);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task ReplanCoreAsync(
        IbrDbContext db, MpavPeriod period, MpavConfig config, string actor, string reason,
        string action, string beforeJson, CancellationToken cancellationToken)
    {
        var live = period.Blocks
            .Where(block => block.State != MpavBlockState.Cancelled)
            .OrderBy(block => block.Order > 0 ? block.Order : int.MaxValue)
            .ThenBy(block => block.StartDate)
            .ThenBy(block => block.Id)
            .ToList();

        // Dos fases para no chocar con UX_MPAV_Bloques_Periodo_Orden.
        for (var i = 0; i < live.Count; i++)
        {
            live[i].Order = TempOrderBase + i;
            live[i].UpdatedAt = Now();
        }
        await SaveWithRetryAsync(db, cancellationToken);

        for (var i = 0; i < live.Count; i++)
        {
            live[i].Order = i + 1;
        }

        var r = MpavCents.Fraction(period.TotalCents);
        if (r > 0 && !period.DecimalConsumed)
        {
            var owner = live.FirstOrDefault(block => block.IncludesDecimal);
            if (owner is null && live.Count > 0)
            {
                // El decimal nunca puede aterrizar en un bloque ya gozado: va al primer bloque
                // vivo que aún no es TAKEN. Si no existe, es un estado inválido explícito.
                var target = live.FirstOrDefault(block => block.State != MpavBlockState.Taken);
                if (target is null)
                {
                    throw new MpavDomainException("DECIMAL_ORPHAN", "El decimal del periodo no puede asignarse a un bloque ya gozado.");
                }

                target.DaysCents += r;
                target.IncludesDecimal = true;
            }
        }
        else if (r == 0)
        {
            foreach (var block in live) block.IncludesDecimal = false;
        }

        var liveDays = live.Sum(block => block.DaysCents);
        if (liveDays > period.TotalCents)
        {
            throw new MpavDomainException("REPLAN_EXCEEDS_TOTAL", "La re-secuenciación supera el total del periodo.");
        }

        foreach (var block in live)
        {
            if (block.EndDate > period.MaxGoceDate)
            {
                throw new MpavDomainException("REPLAN_EXCEEDS_MAX_GOce", "La re-secuenciación supera la fecha máxima de goce.");
            }
        }

        // Invariantes de secuencia: 1..n, sin huecos.
        for (var i = 0; i < live.Count; i++)
        {
            if (live[i].Order != i + 1)
            {
                throw new MpavDomainException("SEQUENCE_GAP", "La secuencia contiene huecos o duplicados.");
            }
        }

        RecomputePeriod(period, config);
        if (period.AdvanceCents > config.MaxAdelanto * 100)
        {
            throw new MpavDomainException(
                "REPLAN_EXCEEDS_ADELANTO",
                "La re-secuenciación deja un adelanto mayor al máximo permitido.",
                $"A={MpavCents.ToDays(period.AdvanceCents)} > MAX={config.MaxAdelanto}");
        }

        period.UpdatedAt = Now();
        await SaveWithRetryAsync(db, cancellationToken);
        await AuditAsync(db, period.Id, action, reason, actor, beforeJson, Snapshot(period), cancellationToken);
    }

    public async Task<MpavBlockView> TransitionAsync(int blockId, string targetState, string actor, CancellationToken cancellationToken = default)
    {
        int periodId;
        await ProbeGate.WaitAsync(cancellationToken);
        try
        {
            await using var probe = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            periodId = await probe.MpavBlocks.Where(block => block.Id == blockId).Select(block => block.PeriodId).FirstOrDefaultAsync(cancellationToken);
        }
        finally
        {
            ProbeGate.Release();
        }

        if (periodId == 0) throw new MpavDomainException("BLOCK_NOT_FOUND", "El bloque ya no existe.");

        var gate = Gate(periodId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var period = await LoadPeriodAsync(db, periodId, cancellationToken);
            var config = await LoadConfigAsync(db, cancellationToken);
            var block = period.Blocks.FirstOrDefault(candidate => candidate.Id == blockId)
                ?? throw new MpavDomainException("BLOCK_NOT_FOUND", "El bloque ya no existe.");
            var before = Snapshot(period);

            if (targetState == MpavBlockState.Cancelled)
            {
                throw new MpavDomainException("USE_CANCEL", "La cancelación debe pasar por CancelBlockAsync para re-secuenciar.");
            }

            if (!IsAllowed(block.State, targetState))
            {
                throw new MpavDomainException("INVALID_TRANSITION", $"Transición inválida: {block.State} → {targetState}.", $"block={block.Id}");
            }

            if (targetState is MpavBlockState.Approved or MpavBlockState.Taken)
            {
                var r = MpavCents.Fraction(period.TotalCents);
                if (r > 0 && !period.DecimalConsumed && !block.IncludesDecimal)
                {
                    throw new MpavDomainException("DECIMAL_PENDIENTE", "La primera solicitud aprobada debe incluir el decimal del periodo.");
                }
            }

            block.State = targetState;
            block.UpdatedAt = Now();
            if (block.IncludesDecimal && targetState is MpavBlockState.Approved or MpavBlockState.Taken)
            {
                period.DecimalConsumed = true;
            }

            RecomputePeriod(period, config);
            if (period.AdvanceCents > config.MaxAdelanto * 100)
            {
                throw new MpavDomainException(
                    "TRANSITION_EXCEEDS_ADELANTO",
                    "La transición deja un adelanto mayor al máximo permitido.",
                    $"A={MpavCents.ToDays(period.AdvanceCents)} > MAX={config.MaxAdelanto}");
            }

            period.UpdatedAt = Now();
            await SaveWithRetryAsync(db, cancellationToken);
            await AuditAsync(db, period.Id, "TRANSITION", targetState, actor, before, Snapshot(period), cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return ToView(block);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<MpavDriftResult> CheckTDriftAsync(
        int periodId, int currentTotalCents, DateTime c4CalculatedAt, string actor,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var period = await db.MpavPeriods.FirstOrDefaultAsync(candidate => candidate.Id == periodId, cancellationToken)
            ?? throw new MpavDomainException("PERIOD_NOT_FOUND", "El periodo MPAV no existe.");

        var expectedHash = SnapshotHash(currentTotalCents, c4CalculatedAt);
        var hasDrift = period.TotalCents != currentTotalCents
            || (period.SnapshotC4Hash is not null && !string.Equals(period.SnapshotC4Hash, expectedHash, StringComparison.Ordinal));

        if (hasDrift)
        {
            db.MpavAudits.Add(new MpavAudit
            {
                PeriodId = periodId,
                Action = "T_DRIFT",
                Reason = "El snapshot de T cambió respecto de C4",
                Actor = Trim(actor, 150),
                BeforeJson = $"{{\"TotalCents\":{period.TotalCents},\"Hash\":\"{period.SnapshotC4Hash}\"}}",
                AfterJson = $"{{\"TotalCents\":{currentTotalCents},\"Hash\":\"{expectedHash}\"}}",
                CreatedAt = Now()
            });
            await SaveWithRetryAsync(db, cancellationToken);
        }
        else if (period.SnapshotC4Hash is null)
        {
            period.SnapshotC4Hash = expectedHash;
            period.SnapshotC4CalculatedAt = c4CalculatedAt;
            period.UpdatedAt = Now();
            await SaveWithRetryAsync(db, cancellationToken);
        }

        return new MpavDriftResult(hasDrift, period.TotalCents, currentTotalCents, period.SnapshotC4Hash, expectedHash);
    }

    private static string SnapshotHash(int totalCents, DateTime calculatedAt)
    {
        var payload = System.Text.Encoding.UTF8.GetBytes($"{totalCents}|{calculatedAt:O}");
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
    }

    private static async Task SaveWithRetryAsync(IbrDbContext db, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (Exception exception) when (attempt < 3 && IsTransientConcurrency(exception))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(40 * attempt), cancellationToken);
            }
        }
    }

    private static bool IsTransientConcurrency(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbUpdateConcurrencyException) return true;
            var message = current.Message;
            if (message.Contains("1205", StringComparison.Ordinal)
                || message.Contains("deadlock", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<MpavParameters> GetParametersAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return ToParameters(await LoadConfigAsync(db, cancellationToken));
    }

    public async Task<MpavParameters> SaveParametersAsync(MpavParameters parameters, CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var config = await db.MpavConfigs.FirstOrDefaultAsync(candidate => candidate.Id == 1, cancellationToken);
        if (config is null)
        {
            config = new MpavConfig { Id = 1 };
            db.MpavConfigs.Add(config);
        }

        config.BloqueA = parameters.BloqueA;
        config.BloqueB = parameters.BloqueB;
        config.UmbralLibre = parameters.UmbralLibre;
        config.UmbralFlex = parameters.UmbralFlex;
        config.MesesUrgAlta = parameters.MesesUrgAlta;
        config.MesesUrgMedia = parameters.MesesUrgMedia;
        config.MaxAdelanto = parameters.MaxAdelanto;
        config.PermiteAdelanto = parameters.PermiteAdelanto;
        config.PermiteCancelarObligatorio = parameters.PermiteCancelarObligatorio;
        config.PermiteCancelarAprobado = parameters.PermiteCancelarAprobado;
        config.UpdatedAt = Now();
        await SaveWithRetryAsync(db, cancellationToken);
        return ToParameters(config);
    }

    private static bool IsAllowed(string from, string to) => (from, to) switch
    {
        (MpavBlockState.Planned, MpavBlockState.PendingApproval) => true,
        (MpavBlockState.Planned, MpavBlockState.Approved) => true,
        (MpavBlockState.PendingApproval, MpavBlockState.Approved) => true,
        (MpavBlockState.Approved, MpavBlockState.Taken) => true,
        _ => false
    };

    private static void RecomputePeriod(MpavPeriod period, MpavConfig config)
    {
        var used = period.Blocks.Where(block => block.State == MpavBlockState.Taken).Sum(block => block.DaysCents);
        var reserved = period.Blocks
            .Where(block => block.State is MpavBlockState.Planned or MpavBlockState.PendingApproval or MpavBlockState.Approved)
            .Sum(block => block.DaysCents);
        period.UsedCents = used;
        period.ReservedCents = reserved;
        period.AdvanceCents = Math.Max(0, used + reserved - period.AccruedTodayCents);
        period.Version++;
    }

    private static async Task<MpavPeriod> LoadPeriodAsync(IbrDbContext db, int periodId, CancellationToken cancellationToken) =>
        await db.MpavPeriods
            .Include(period => period.Blocks)
            .FirstOrDefaultAsync(period => period.Id == periodId, cancellationToken)
        ?? throw new MpavDomainException("PERIOD_NOT_FOUND", "El periodo MPAV no existe.");

    private static async Task<MpavConfig> LoadConfigAsync(IbrDbContext db, CancellationToken cancellationToken) =>
        await db.MpavConfigs.FirstOrDefaultAsync(config => config.Id == 1, cancellationToken) ?? new MpavConfig();

    private static MpavParameters ToParameters(MpavConfig config) => new(
        config.BloqueA, config.BloqueB, config.UmbralLibre, config.UmbralFlex,
        config.MesesUrgAlta, config.MesesUrgMedia, config.MaxAdelanto,
        config.PermiteAdelanto, config.PermiteCancelarObligatorio, config.PermiteCancelarAprobado);

    private static async Task AuditAsync(
        IbrDbContext db, int periodId, string action, string reason, string actor,
        string beforeJson, string afterJson, CancellationToken cancellationToken)
    {
        db.MpavAudits.Add(new MpavAudit
        {
            PeriodId = periodId,
            Action = action,
            Reason = Trim(reason, 500),
            Actor = Trim(actor, 150),
            BeforeJson = beforeJson,
            AfterJson = afterJson,
            CreatedAt = DateTime.UtcNow
        });
        await SaveWithRetryAsync(db, cancellationToken);
    }

    private static string Snapshot(MpavPeriod period) => JsonSerializer.Serialize(new
    {
        period.Id,
        period.EmployeeId,
        period.PeriodLabel,
        period.TotalCents,
        period.UsedCents,
        period.ReservedCents,
        period.AccruedTodayCents,
        period.AdvanceCents,
        period.DecimalConsumed,
        period.Mode,
        Blocks = period.Blocks
            .OrderBy(block => block.Order)
            .Select(block => new
            {
                block.Id,
                block.Order,
                block.DaysCents,
                block.State,
                block.IncludesDecimal,
                block.Mandatory,
                Start = block.StartDate.ToString("yyyy-MM-dd"),
                End = block.EndDate.ToString("yyyy-MM-dd")
            })
            .ToList()
    });

    private static MpavPeriodView ToView(MpavPeriod period) => new(
        period.Id,
        period.EmployeeId,
        period.PeriodLabel,
        period.TotalCents,
        period.UsedCents,
        period.ReservedCents,
        period.AccruedTodayCents,
        period.AdvanceCents,
        period.DecimalConsumed,
        MpavCents.Fraction(period.TotalCents),
        period.MaxGoceDate,
        period.Mode,
        period.Blocks
            .Where(block => block.State != MpavBlockState.Cancelled)
            .OrderBy(block => block.Order)
            .Select(ToView)
            .ToList());

    private static MpavBlockView ToView(MpavBlock block) => new(
        block.Id, block.Order, block.DaysCents, block.State, block.IncludesDecimal,
        block.Mandatory, block.StartDate, block.EndDate);

    private static int MonthsBetween(DateTime from, DateOnly to)
    {
        var target = new DateOnly(from.Year, from.Month, from.Day);
        var months = (to.Year - target.Year) * 12 + to.Month - target.Month;
        if (to.Day < target.Day) months--;
        return Math.Max(0, months);
    }

    private static string Trim(string value, int max) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim()[..Math.Min(value.Trim().Length, max)];

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;

    private static SemaphoreSlim Gate(int periodId) => Gates.GetOrAdd(periodId, _ => new SemaphoreSlim(1, 1));
}
