using System.Data;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Vacations;

/// <summary>Runs a bounded, explicit list through the official vacation history projector.</summary>
public sealed class VacationHistoryReprojectionService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationHistoryService historyService,
    TimeProvider clock,
    ILogger<VacationHistoryReprojectionService> logger) : IVacationHistoryReprojectionService
{
    private const string ApplicationLockResource = "Ibr:VacationHistory:FocusedReprojection";
    private static readonly SemaphoreSlim LocalGate = new(1, 1);

    public async Task<VacationHistoryReprojectionResult> ReprojectAsync(
        IReadOnlyList<int> employeeIds,
        string actor,
        CancellationToken cancellationToken = default)
    {
        Validate(employeeIds, actor);
        if (!await LocalGate.WaitAsync(0, cancellationToken))
            throw new InvalidOperationException("Ya hay una reproyección focalizada en curso.");

        try
        {
            await using var lockContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var sqlServerLockAcquired = false;
            try
            {
                if (lockContext.Database.IsSqlServer())
                {
                    await lockContext.Database.OpenConnectionAsync(cancellationToken);
                    await using var command = lockContext.Database.GetDbConnection().CreateCommand();
                    command.CommandText = "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive', @LockOwner='Session', @LockTimeout=0; SELECT @r;";
                    var parameter = command.CreateParameter();
                    parameter.ParameterName = "@resource";
                    parameter.Value = ApplicationLockResource;
                    command.Parameters.Add(parameter);
                    var result = await command.ExecuteScalarAsync(cancellationToken);
                    if (result is null || result == DBNull.Value || Convert.ToInt32(result) < 0)
                        throw new InvalidOperationException("Ya hay una reproyección focalizada en curso en otra instancia.");
                    sqlServerLockAcquired = true;
                }

                return await RunEmployeesAsync(employeeIds, actor, cancellationToken);
            }
            finally
            {
                if (sqlServerLockAcquired && lockContext.Database.GetDbConnection().State == ConnectionState.Open)
                {
                    await using var release = lockContext.Database.GetDbConnection().CreateCommand();
                    release.CommandText = "EXEC sys.sp_releaseapplock @Resource=@resource, @LockOwner='Session';";
                    var parameter = release.CreateParameter();
                    parameter.ParameterName = "@resource";
                    parameter.Value = ApplicationLockResource;
                    release.Parameters.Add(parameter);
                    await release.ExecuteNonQueryAsync(CancellationToken.None);
                }
            }
        }
        finally
        {
            LocalGate.Release();
        }
    }

    private async Task<VacationHistoryReprojectionResult> RunEmployeesAsync(
        IReadOnlyList<int> employeeIds,
        string actor,
        CancellationToken cancellationToken)
    {
        var startedAt = clock.GetUtcNow();
        var results = new List<VacationHistoryReprojectionEmployeeResult>(employeeIds.Count);
        foreach (var employeeId in employeeIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var projection = await historyService.SuperponerAsync(employeeId, actor, cancellationToken);
                results.Add(new(employeeId, true, projection, null));
                logger.LogInformation(
                    "Reproyección focalizada completada por {Actor} para EmployeeID {EmployeeId}: {RowsCreated} creadas, {RowsUpdated} actualizadas, {RowsRetired} retiradas, saldo {Balance}.",
                    actor, employeeId, projection.RowsCreated, projection.RowsUpdated, projection.RowsRetired, projection.Saldo);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                results.Add(new(employeeId, false, null, exception.Message));
                logger.LogError(exception,
                    "Reproyección focalizada fallida por {Actor} para EmployeeID {EmployeeId}.", actor, employeeId);
            }
        }

        return new(actor, startedAt, clock.GetUtcNow(), results);
    }

    private static void Validate(IReadOnlyList<int> employeeIds, string actor)
    {
        if (string.IsNullOrWhiteSpace(actor))
            throw new ArgumentException("Se requiere el actor autenticado.", nameof(actor));
        if (employeeIds is null || employeeIds.Count is < 1 or > 100)
            throw new ArgumentException("Indica entre 1 y 100 EmployeeID explícitos.", nameof(employeeIds));
        if (employeeIds.Any(id => id <= 0) || employeeIds.Distinct().Count() != employeeIds.Count)
            throw new ArgumentException("La lista debe contener EmployeeID positivos y sin duplicados.", nameof(employeeIds));
    }
}
