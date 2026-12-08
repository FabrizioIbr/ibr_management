using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Ibr.Application.Buk;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Buk;

/// <summary>
/// Per-employee SQL Server session lock shared by complete earned_vacations readers/writers.
/// The lock spans the HTTP fetch and short persistence/close operations, without holding a transaction.
/// </summary>
public sealed class VacationBukFeedCoordinator(IDbContextFactory<IbrDbContext> dbContextFactory)
    : IVacationBukFeedCoordinator
{
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> LocalLocks = new();

    public async Task<IAsyncDisposable> EnterAsync(int employeeId, CancellationToken cancellationToken = default)
    {
        if (employeeId <= 0) throw new ArgumentOutOfRangeException(nameof(employeeId));
        var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        try
        {
            if (!db.Database.IsSqlServer())
            {
                var semaphore = LocalLocks.GetOrAdd(employeeId, _ => new SemaphoreSlim(1, 1));
                await semaphore.WaitAsync(cancellationToken);
                return new LocalLease(db, semaphore);
            }

            var connection = db.Database.GetDbConnection();
            await db.Database.OpenConnectionAsync(cancellationToken);
            try
            {
                var timer = Stopwatch.StartNew();
                int result;
                do
                {
                    result = await ExecuteLockCommandAsync(connection,
                        "DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive', @LockOwner='Session', @LockTimeout=1000; SELECT @r;",
                        $"VacationBukFeed:Employee:{employeeId}", cancellationToken);
                    if (result != -1) break;
                    if (timer.Elapsed >= TimeSpan.FromSeconds(60))
                        throw new TimeoutException($"Tiempo agotado esperando el bloqueo de earned_vacations para EmployeeID {employeeId}.");
                    await Task.Delay(100, cancellationToken);
                } while (true);
                if (result < 0)
                    throw new InvalidOperationException($"No se pudo adquirir el bloqueo de earned_vacations para EmployeeID {employeeId} (código SQL {result}).");
                return new SqlLease(db, connection, employeeId);
            }
            catch
            {
                await db.Database.CloseConnectionAsync();
                throw;
            }
        }
        catch (Exception exception) when (cancellationToken.IsCancellationRequested && IsSqlCancellation(exception))
        {
            await db.DisposeAsync();
            throw new OperationCanceledException(
                "La espera del bloqueo de earned_vacations fue cancelada.", exception, cancellationToken);
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    private static bool IsSqlCancellation(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is OperationCanceledException) return true;
            if (current is SqlException && current.Message.Contains("cancel", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static async Task<int> ExecuteLockCommandAsync(
        DbConnection connection, string sql, string resource, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 5;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@resource";
        parameter.Value = resource;
        command.Parameters.Add(parameter);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
    }

    private sealed class LocalLease(IbrDbContext db, SemaphoreSlim semaphore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            semaphore.Release();
            await db.DisposeAsync();
        }
    }

    private sealed class SqlLease(IbrDbContext db, DbConnection connection, int employeeId) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                _ = await ExecuteLockCommandAsync(connection,
                    "DECLARE @r int; EXEC @r = sys.sp_releaseapplock @Resource=@resource, @LockOwner='Session'; SELECT @r;",
                    $"VacationBukFeed:Employee:{employeeId}", CancellationToken.None);
            }
            catch
            {
                // Cerrar esta conexión también libera todos sus session locks; no ocultar una
                // excepción del trabajo protegido por un error secundario de liberación.
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
                await db.DisposeAsync();
            }
        }
    }
}
