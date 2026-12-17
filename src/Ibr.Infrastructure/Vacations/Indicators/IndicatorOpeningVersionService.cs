using System.Data;
using System.Data.Common;
using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Indicators;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Vacations.Indicators;

internal sealed class IndicatorOpeningVersionService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IIndicatorSnapshotService snapshots,
    TimeProvider clock,
    IImpersonationWriteGuard? writeGuard = null,
    ILogger<IndicatorOpeningVersionService>? logger = null) : IIndicatorOpeningVersionService
{
    private static readonly SemaphoreSlim NonSqlServerGate = new(1, 1);

    public async Task<IndicatorOpeningVersionResult> CaptureNextOpeningVersionAsync(
        int anio,
        int mes,
        short expectedCurrentVersion,
        bool allowOffSchedule,
        CancellationToken cancellationToken = default)
    {
        if (anio is < 2000 or > 2100) throw new ArgumentOutOfRangeException(nameof(anio));
        if (mes is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(mes));
        if (expectedCurrentVersion < 0) throw new ArgumentOutOfRangeException(nameof(expectedCurrentVersion));
        if (writeGuard is null)
            throw new InvalidOperationException("No se configuró el guard de escritura para versionar capturas.");

        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var sqlServer = db.Database.IsSqlServer();
        var resource = $"Indicadores:{anio:D4}-{mes:D2}:apertura:versionado";
        var fallbackGateHeld = false;
        var sqlLockHeld = false;
        try
        {
            if (sqlServer)
            {
                await db.Database.OpenConnectionAsync(cancellationToken);
                await AcquireSqlServerLockAsync(db.Database.GetDbConnection(), resource, cancellationToken);
                sqlLockHeld = true;
            }
            else
            {
                await NonSqlServerGate.WaitAsync(cancellationToken);
                fallbackGateHeld = true;
            }

            var manifestVersions = await db.IndicatorCaptureManifests.AsNoTracking()
                .Where(row => row.Anio == anio && row.Mes == mes && row.CicloHito == "apertura"
                    && row.VersionCalculo == 2)
                .Select(row => row.CapturaVersion)
                .ToListAsync(cancellationToken);
            var snapshotVersions = await db.IndicatorSnapshots.AsNoTracking()
                .Where(row => row.Anio == anio && row.Mes == mes && row.CicloHito == "apertura"
                    && row.VersionCalculo == 2)
                .Select(row => row.CapturaVersion)
                .Distinct()
                .ToListAsync(cancellationToken);
            var currentVersion = manifestVersions.Concat(snapshotVersions).DefaultIfEmpty((short)0).Max();
            if (currentVersion != expectedCurrentVersion)
                throw new IndicatorOpeningVersionConflictException(expectedCurrentVersion, currentVersion);
            if (currentVersion == short.MaxValue)
                throw new InvalidOperationException("Se alcanzó el máximo número de versiones para la apertura.");

            var nextVersion = (short)(currentVersion + 1);
            var captureDate = clock.PeruToday();
            var capture = await snapshots.CaptureAsync(anio, mes, SnapshotMode.Apertura,
                cancellationToken, captureDate, allowOffSchedule, captureVersion: nextVersion);
            if (capture.MotivoOmission is not null)
                throw new IndicatorOpeningCaptureFailedException(nextVersion, capture.MotivoOmission);

            logger?.LogInformation(
                "Apertura de Indicadores versionada: ciclo={Cycle}; versionAnterior={PreviousVersion}; versionNueva={NewVersion}; fueraCalendario={AllowOffSchedule}; referencia={CaptureDate}.",
                $"{anio:D4}-{mes:D2}", currentVersion, nextVersion, allowOffSchedule, captureDate);
            return new IndicatorOpeningVersionResult(currentVersion, nextVersion, capture);
        }
        finally
        {
            if (sqlLockHeld)
            {
                await ReleaseSqlServerLockAsync(db.Database.GetDbConnection(), resource, CancellationToken.None);
                await db.Database.CloseConnectionAsync();
            }
            if (fallbackGateHeld) NonSqlServerGate.Release();
        }
    }

    private static async Task AcquireSqlServerLockAsync(
        DbConnection connection,
        string resource,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "DECLARE @lockResult int; EXEC @lockResult = sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive', @LockOwner='Session', @LockTimeout=30000; IF @lockResult < 0 THROW 51095, 'No se pudo obtener el bloqueo de versionado de Indicadores.', 1;";
        AddResourceParameter(command, resource);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ReleaseSqlServerLockAsync(
        DbConnection connection,
        string resource,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "EXEC sys.sp_releaseapplock @Resource=@resource, @LockOwner='Session';";
        AddResourceParameter(command, resource);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddResourceParameter(DbCommand command, string resource)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@resource";
        parameter.DbType = DbType.String;
        parameter.Value = resource;
        command.Parameters.Add(parameter);
    }
}

public sealed class IndicatorOpeningVersionConflictException(short expectedVersion, short currentVersion)
    : InvalidOperationException($"La última versión cambió de {expectedVersion} a {currentVersion}. Actualiza el estado antes de solicitar otra captura.")
{
    public short ExpectedVersion { get; } = expectedVersion;
    public short CurrentVersion { get; } = currentVersion;
}

public sealed class IndicatorOpeningCaptureFailedException(short captureVersion, string reason)
    : InvalidOperationException($"No se generó la versión {captureVersion} de la apertura: {reason}.")
{
    public short CaptureVersion { get; } = captureVersion;
    public string Reason { get; } = reason;
}
