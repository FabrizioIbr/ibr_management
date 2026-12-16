using Ibr.Application.Time;
using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;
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
    private const string IndicatorsDependencyLockResource = "iBr.Management.Indicators.VacationDependency";
    private static readonly SemaphoreSlim NonSqlGate = new(1, 1);
    private static readonly SemaphoreSlim NonSqlIndicatorsDependencyGate = new(1, 1);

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

    /// <summary>
    /// Retiene un lock compartido durante la captura oficial de Indicadores. La sincronización
    /// de Vacaciones usa el modo exclusivo del mismo recurso y no puede modificar el LedgerFinal
    /// mientras se calcula la fotografía.
    /// </summary>
    public async Task<IAsyncDisposable?> TryEnterIndicatorsCaptureAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await AcquireAsync("Shared", timeoutMilliseconds: 250, cancellationToken);
        }
        catch (VacationPlanningSyncRunningException)
        {
            return null;
        }
    }

    /// <summary>Serializa la resolución automática de la dependencia entre ambas capturas.</summary>
    public async Task<IAsyncDisposable?> TryEnterIndicatorsDependencyAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await AcquireAsync(
                "Exclusive", timeoutMilliseconds: 0, cancellationToken, IndicatorsDependencyLockResource);
        }
        catch (VacationPlanningSyncRunningException)
        {
            return null;
        }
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
        CancellationToken cancellationToken,
        string resource = LockResource)
    {
        var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        try
        {
            if (!db.Database.IsSqlServer())
            {
                var semaphore = resource == IndicatorsDependencyLockResource
                    ? NonSqlIndicatorsDependencyGate
                    : NonSqlGate;
                if (!await semaphore.WaitAsync(timeoutMilliseconds, cancellationToken))
                {
                    throw new VacationPlanningSyncRunningException();
                }

                return new PlanningLease(db, semaphore, resource);
            }

            await db.Database.OpenConnectionAsync(cancellationToken);
            var connection = db.Database.GetDbConnection();
            int result;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource=@resource, @LockMode=@mode, @LockOwner='Session', @LockTimeout=@timeout; SELECT @result;";
                Add(command, "@resource", resource);
                Add(command, "@mode", lockMode);
                Add(command, "@timeout", timeoutMilliseconds);
                result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
            }

            if (result < 0)
            {
                throw new VacationPlanningSyncRunningException();
            }

            if (cancellationToken.IsCancellationRequested)
            {
                await ReleaseAppLockAsync(db, resource);
                throw new OperationCanceledException(cancellationToken);
            }

            return new PlanningLease(db, releaseSemaphore: null, resource);
        }
        catch
        {
            await SafeCloseAsync(db);
            await db.DisposeAsync();
            throw;
        }
    }

    private static async Task ReleaseAppLockAsync(IbrDbContext db, string resource)
    {
        if (!db.Database.IsSqlServer()) return;

        try
        {
            var connection = db.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
            {
                await connection.OpenAsync(CancellationToken.None);
            }

            await using var command = connection.CreateCommand();
            command.CommandText = "IF APPLOCK_MODE('public', @resource, 'Session') IS NOT NULL " +
                                  "EXEC sys.sp_releaseapplock @Resource=@resource, @LockOwner='Session';";
            Add(command, "@resource", resource);
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }
        catch
        {
            if (db.Database.GetDbConnection() is SqlConnection sqlConnection)
            {
                SqlConnection.ClearPool(sqlConnection);
            }
        }
    }

    private static async Task SafeCloseAsync(IbrDbContext db)
    {
        try
        {
            if (db.Database.IsSqlServer())
            {
                await db.Database.CloseConnectionAsync();
            }
        }
        catch
        {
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

    private sealed class PlanningLease(IbrDbContext db, SemaphoreSlim? releaseSemaphore, string resource) : IAsyncDisposable
    {
        private int _disposed;

        public IbrDbContext Db => db;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            releaseSemaphore?.Release();

            await ReleaseAppLockAsync(db, resource);
            await SafeCloseAsync(db);
            await db.DisposeAsync();
        }
    }
}
