using System.Data;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Herramienta de reparacion de cierres V2. Detecta cierres cuyo derecho objetivo incluyo
/// bolsas Buk que no son el derecho anual, calcula el residual real y solo repara los casos
/// aprobados explicitamente. La deteccion reutiliza las reglas de
/// <see cref="VacationPeriodCloseV2"/>; no duplica el calculo contable.
/// </summary>
public sealed class VacationClosingRepairService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock)
{
    public async Task<IReadOnlyList<VacationClosingRepairDiagnostic>> DiagnoseAsync(
        int? employeeId = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var closures = await db.VacationClosures
            .AsNoTracking()
            .Where(closure => employeeId == null || closure.EmployeeId == employeeId)
            .OrderBy(closure => closure.EmployeeId)
            .ThenBy(closure => closure.Period)
            .ThenBy(closure => closure.Id)
            .ToListAsync(cancellationToken);

        var result = new List<VacationClosingRepairDiagnostic>(closures.Count);
        foreach (var closure in closures)
            result.Add(await DiagnoseAsync(db, closure, cancellationToken));

        return result;
    }

    public async Task<IReadOnlyList<VacationClosingRepairApplyResult>> ApplyAsync(
        IReadOnlyCollection<int> approvedClosureIds,
        string actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approvedClosureIds);
        if (string.IsNullOrWhiteSpace(actor))
            throw new InvalidOperationException("La reparacion exige un actor aprobador.");
        var ids = approvedClosureIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0)
            throw new InvalidOperationException("La reparacion exige al menos un CierreID aprobado.");
        await VacationSystemWriteGuard.Instance.EnsureCanWriteAsync(cancellationToken);

        var result = new List<VacationClosingRepairApplyResult>(ids.Length);
        foreach (var closureId in ids)
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var applyResult = await db.Database.CreateExecutionStrategy().ExecuteAsync(
                async () => await ApplyOneAsync(db, closureId, actor, cancellationToken));
            result.Add(applyResult);
        }

        return result;
    }

    private async Task<VacationClosingRepairApplyResult> ApplyOneAsync(
        IbrDbContext db,
        int closureId,
        string actor,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        try
        {
            await AcquireRepairLockAsync(db, cancellationToken);
            var closure = await db.VacationClosures
                .FirstOrDefaultAsync(row => row.Id == closureId, cancellationToken);
            if (closure is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new VacationClosingRepairApplyResult(
                    closureId, VacationClosingRepairStatus.NotFound, "No existe el cierre.");
            }

            var diagnostic = await DiagnoseAsync(db, closure, cancellationToken);
            if (diagnostic.Status == VacationClosingRepairStatus.Valid)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new VacationClosingRepairApplyResult(
                    closureId, VacationClosingRepairStatus.AlreadyComplete, diagnostic.Detail);
            }

            if (diagnostic.Status != VacationClosingRepairStatus.Incorrect)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new VacationClosingRepairApplyResult(
                    closureId, diagnostic.Status, diagnostic.Detail);
            }

            var correctionKey = CorrectionKey(closure.Id);
            var existingCorrection = await db.VacationMovements
                .FirstOrDefaultAsync(movement => movement.PostingKey == correctionKey
                                                 && movement.State == VacationMovementState.Vigente,
                    cancellationToken);
            if (existingCorrection is null)
            {
                db.VacationMovements.Add(new VacationMovement
                {
                    EmployeeId = closure.EmployeeId,
                    Type = VacationMovementType.Ajuste,
                    Bag = VacationMovementBag.Legales,
                    Period = closure.Period,
                    Date = closure.CutoffDate,
                    Days = -diagnostic.Difference,
                    ReferenceType = VacationMovementReference.Cierre,
                    ReferenceId = closure.Id,
                    Reason = $"Reparacion cierre V2: {diagnostic.Detail}",
                    State = VacationMovementState.Vigente,
                    CreatedBy = actor,
                    CreatedAt = clock.UtcStamp(),
                    VinculoLaboralId = closure.VinculoLaboralId,
                    EarningPeriodId = closure.EarningPeriodId,
                    PostingKey = correctionKey,
                    SourceSystem = VacationMovementSource.Ibr,
                    SourceRecordKey = $"RepairClosing:{closure.Id}:{diagnostic.OriginalMovementId}",
                });
            }
            else if (Math.Abs(existingCorrection.Days + diagnostic.Difference) > 0.01m)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new VacationClosingRepairApplyResult(
                    closureId, VacationClosingRepairStatus.Ambiguous,
                    "Existe una correccion con un importe distinto; requiere revision.");
            }

            closure.EarnedDays = diagnostic.CorrectTarget;
            closure.ClosingBalance = decimal.Round(
                diagnostic.CorrectTarget - closure.TakenDays - closure.CompensatedDays,
                4, MidpointRounding.AwayFromZero);

            await db.SaveChangesAsync(cancellationToken);
            await VacationOfficialLedgerProjection.SynchronizeAsync(
                db, [closure.EmployeeId], clock.PeruToday(), clock, cancellationToken, throwOnBlocked: true);
            await transaction.CommitAsync(cancellationToken);
            return new VacationClosingRepairApplyResult(
                closureId, VacationClosingRepairStatus.Applied, diagnostic.Detail);
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new VacationClosingRepairApplyResult(
                closureId, VacationClosingRepairStatus.Failed, exception.Message);
        }
    }

    private async Task<VacationClosingRepairDiagnostic> DiagnoseAsync(
        IbrDbContext db,
        VacationClosure closure,
        CancellationToken cancellationToken)
    {
        var start = closure.CutoffDate.AddYears(-1).AddDays(1);
        var period = new VacationLaborPeriod(
            start, closure.CutoffDate, 0, closure.Period ?? string.Empty, IsFirst: false);
        var evidence = await VacationPeriodCloseV2.TargetRightEvidenceAsync(
            db, closure.EmployeeId, period, closure.RecognizedRights, cancellationToken,
            closure.VinculoLaboralId);
        var currentTarget = closure.EarnedDays;
        var difference = decimal.Round(currentTarget - evidence.Target, 4, MidpointRounding.AwayFromZero);

        if (evidence.Conflict is not null)
        {
            return Diagnostic(closure, evidence.Target, difference, null,
                VacationClosingRepairStatus.Ambiguous, evidence.Conflict);
        }

        if (!evidence.HasEvidence && Math.Abs(difference) > 0.01m)
        {
            return Diagnostic(closure, evidence.Target, difference, null,
                VacationClosingRepairStatus.InsufficientEvidence,
                "No hay evidencia legal anual suficiente para recalcular el cierre.");
        }

        if (Math.Abs(difference) <= 0.01m)
        {
            return Diagnostic(closure, evidence.Target, 0m, null,
                VacationClosingRepairStatus.Valid, "El derecho del cierre coincide.");
        }

        if (difference < 0m)
        {
            return Diagnostic(closure, evidence.Target, difference, null,
                VacationClosingRepairStatus.Ambiguous,
                "El cierre reconoce menos derechos que la evidencia; requiere revision.");
        }

        var original = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == closure.EmployeeId
                               && movement.ReferenceType == VacationMovementReference.Cierre
                               && movement.ReferenceId == closure.Id
                               && movement.State == VacationMovementState.Vigente
                               && movement.Type == VacationMovementType.Devengo
                               && movement.Days > 0m)
            .OrderBy(movement => movement.Id)
            .ToListAsync(cancellationToken);

        if (original.Count != 1 || Math.Abs(original[0].Days - difference) > 0.01m)
        {
            return Diagnostic(closure, evidence.Target, difference, null,
                VacationClosingRepairStatus.Ambiguous,
                "No se pudo identificar un unico movimiento residual original con el importe de la diferencia.");
        }

        if (original[0].OpeningRunId is not null
            || await VacationOpeningReviewPolicy.IsBlockedAsync(db, closure.EmployeeId, cancellationToken))
        {
            return Diagnostic(closure, evidence.Target, difference, original[0].Id,
                VacationClosingRepairStatus.Protected,
                "El cierre esta vinculado a apertura 847 o a un empleado de baja confianza.");
        }

        return Diagnostic(closure, evidence.Target, difference, original[0].Id,
            VacationClosingRepairStatus.Incorrect,
            $"Derecho actual {currentTarget:0.##}; derecho anual correcto {evidence.Target:0.##}; " +
            $"diferencia {difference:0.##}.");
    }

    private static VacationClosingRepairDiagnostic Diagnostic(
        VacationClosure closure,
        decimal correctTarget,
        decimal difference,
        int? originalMovementId,
        string status,
        string detail) =>
        new(closure.Id, closure.EmployeeId, closure.VinculoLaboralId, closure.Period,
            closure.EarnedDays, correctTarget, difference, originalMovementId, status, detail);

    private static string CorrectionKey(int closureId) => $"RepairClosing:{closureId}:v1";

    private static async Task AcquireRepairLockAsync(
        IbrDbContext db,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsSqlServer()) return;
        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("La reparacion requiere una transaccion activa.");
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandTimeout = 120;
        command.CommandText =
            "DECLARE @resultado INT; " +
            "EXEC @resultado = sp_getapplock " +
            " @Resource = N'VacationClosingRepair:Global', @LockMode = 'Exclusive', " +
            " @LockOwner = 'Transaction', @LockTimeout = 60000; " +
            "SELECT @resultado;";
        var result = await command.ExecuteScalarAsync(cancellationToken);
        if (result is null || result == DBNull.Value || Convert.ToInt32(result) < 0)
            throw new InvalidOperationException("No se pudo adquirir el bloqueo de reparacion de cierres.");
    }
}

public static class VacationClosingRepairStatus
{
    public const string Incorrect = "Incorrecto";
    public const string Valid = "Correcto";
    public const string Ambiguous = "Ambiguedad";
    public const string InsufficientEvidence = "EvidenciaInsuficiente";
    public const string Protected = "Protegido";
    public const string Applied = "Aplicado";
    public const string AlreadyComplete = "YaCompletado";
    public const string NotFound = "NoEncontrado";
    public const string Failed = "Fallido";
}

public sealed record VacationClosingRepairDiagnostic(
    int ClosureId,
    int EmployeeId,
    string? VinculoLaboralId,
    string? Period,
    decimal CurrentTarget,
    decimal CorrectTarget,
    decimal Difference,
    int? OriginalMovementId,
    string Status,
    string Detail);

public sealed record VacationClosingRepairApplyResult(
    int ClosureId,
    string Status,
    string Detail);
