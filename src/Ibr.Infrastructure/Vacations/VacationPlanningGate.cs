using Ibr.Application.Time;
using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Data.Common;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Usa un application lock de SQL Server compartido por el endpoint 3 y las mutaciones de planes.
/// Así, el run no puede empezar entre la comprobación y una escritura, y viceversa.
/// </summary>
public sealed class VacationPlanningGate(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    IImpersonationWriteGuard? writeGuard = null) : IVacationPlanningGate
{
    public const int VacationEndpointId = 3;
    private const string LockResource = "iBr.Management.VacationPlanning.Endpoint3";
    private static readonly SemaphoreSlim NonSqlGate = new(1, 1);

    public async Task<IAsyncDisposable> EnterPlanningWriteAsync(CancellationToken cancellationToken = default)
    {
        var lease = await AcquireAsync("Shared", timeoutMilliseconds: 250, cancellationToken);
        try
        {
            if (await HasRunningAsync(lease.Db, cancellationToken))
                throw new VacationPlanningSyncRunningException();
            return lease;
        }
        catch
        {
            await lease.DisposeAsync();
            throw;
        }
    }

    public async Task<IAsyncDisposable?> TryEnterPlanningReconciliationAsync(CancellationToken cancellationToken = default)
    {
        PlanningLease lease;
        try
        {
            lease = await AcquireAsync("Shared", timeoutMilliseconds: 250, cancellationToken);
        }
        catch (VacationPlanningSyncRunningException)
        {
            return null;
        }

        try
        {
            if (await HasRunningAsync(lease.Db, cancellationToken))
            {
                await lease.DisposeAsync();
                return null;
            }
            return lease;
        }
        catch
        {
            await lease.DisposeAsync();
            throw;
        }
    }

    public async Task<IAsyncDisposable> EnterVacationSyncAsync(
        int endpointId,
        CancellationToken cancellationToken = default)
    {
        if (endpointId != VacationEndpointId) return NoopAsyncDisposable.Instance;
        return await AcquireAsync("Exclusive", timeoutMilliseconds: 10_000, cancellationToken);
    }

    public async Task<bool> IsVacationSyncRunningAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var active = await db.IntegrationRuns
            .Where(run => run.EndpointId == VacationEndpointId && run.Status == IntegrationRunStatus.Running)
            .OrderByDescending(run => run.StartedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (active is null) return false;

        // El cleanup al iniciar la aplicación cierra runs interrumpidos; esta comprobación también
        // recupera ejecuciones huérfanas si el proceso cayó sin que hubiera un reinicio completo.
        if (active.StartedAt < clock.UtcStamp().AddMinutes(-45))
        {
            IAsyncDisposable recoveryLease;
            try
            {
                recoveryLease = await AcquireAsync("Exclusive", timeoutMilliseconds: 0, cancellationToken);
            }
            catch (VacationPlanningSyncRunningException)
            {
                return true;
            }

            await using (recoveryLease)
            {
                var current = await db.IntegrationRuns
                    .FirstOrDefaultAsync(run => run.RunId == active.RunId && run.Status == IntegrationRunStatus.Running, cancellationToken);
                if (current is null) return false;
                if (current.StartedAt >= clock.UtcStamp().AddMinutes(-45)) return true;

                if (writeGuard is not null)
                    await writeGuard.EnsureCanWriteAsync(cancellationToken);
                current.Status = IntegrationRunStatus.Failed;
                current.FinishedAt = clock.UtcStamp();
                current.ErrorMessage = "Interrumpida: la ejecución superó el tiempo máximo operativo.";
                await db.SaveChangesAsync(cancellationToken);
                return false;
            }
        }

        return true;
    }

    private async Task<PlanningLease> AcquireAsync(
        string lockMode,
        int timeoutMilliseconds,
        CancellationToken cancellationToken)
    {
        var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        try
        {
            if (!db.Database.IsSqlServer())
            {
                if (!await NonSqlGate.WaitAsync(timeoutMilliseconds, cancellationToken))
                {
                    await db.DisposeAsync();
                    throw new VacationPlanningSyncRunningException();
                }

                return new PlanningLease(db, releaseSemaphore: true);
            }

            await db.Database.OpenConnectionAsync(cancellationToken);
            var connection = db.Database.GetDbConnection();
            await using var command = connection.CreateCommand();
            command.CommandText = "DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource=@resource, @LockMode=@mode, @LockOwner='Session', @LockTimeout=@timeout; SELECT @result;";
            Add(command, "@resource", LockResource);
            Add(command, "@mode", lockMode);
            Add(command, "@timeout", timeoutMilliseconds);
            var result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
            if (result < 0)
            {
                await db.Database.CloseConnectionAsync();
                await db.DisposeAsync();
                throw new VacationPlanningSyncRunningException();
            }

            return new PlanningLease(db, releaseSemaphore: false);
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    private static async Task<bool> HasRunningAsync(IbrDbContext db, CancellationToken cancellationToken) =>
        await db.IntegrationRuns.AsNoTracking().AnyAsync(
            run => run.EndpointId == VacationEndpointId && run.Status == IntegrationRunStatus.Running,
            cancellationToken);

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private sealed class PlanningLease(IbrDbContext db, bool releaseSemaphore) : IAsyncDisposable
    {
        private int _disposed;

        public IbrDbContext Db => db;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (releaseSemaphore) NonSqlGate.Release();
            if (db.Database.IsSqlServer())
                await db.Database.CloseConnectionAsync();
            await db.DisposeAsync();
        }
    }
}
