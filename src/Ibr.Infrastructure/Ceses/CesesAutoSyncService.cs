using Ibr.Application.Ceses;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Ceses;

internal sealed class CesesAutoSyncService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IActivoVerificacionService activos,
    IOptions<CesesAutoSyncOptions> options) : ICesesAutoSyncService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<IReadOnlyList<int>> SelectEligibleAsync(int take, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.CesadoProcesos.AsNoTracking()
            .Where(item => item.SeguimientoActivo
                           && (item.CompanyID == null || item.CompanyID == 2))
            .Where(item => item.EstadoVerificacionActivos == CesadoProcesoEstado.SinVerificar
                           || item.EstadoVerificacionActivos == CesadoProcesoEstado.ConActivos
                           || item.EstadoVerificacionActivos == CesadoProcesoEstado.EnDevolucion
                           || item.EstadoVerificacionActivos == CesadoProcesoEstado.Discrepancia
                           || item.EstadoVerificacionActivos == CesadoProcesoEstado.SinEvidencia
                           || (item.TieneActivoVerificado == true && item.Activos.Any(activo =>
                               activo.EstadoActivo == ZohoKardexEstado.Asignado
                               || activo.EstadoActivo == ZohoKardexEstado.AsignadoTemporal))
                           || item.Traslados.Any(solicitud =>
                               solicitud.EstadoGeneral != SolicitudEstadoCatalogo.SinContabilizar
                               && solicitud.EstadoGeneral != "-None-"
                               && solicitud.EstadoGeneral != SolicitudEstadoCatalogo.CargoRegistrado
                               && solicitud.EstadoGeneral != SolicitudEstadoCatalogo.Rechazado
                               && solicitud.EstadoGeneral != SolicitudEstadoCatalogo.Desistido))
            .OrderBy(item => item.FechaCese)
            .ThenBy(item => item.CesadoProcesoID)
            .Take(Math.Clamp(take, 1, 200))
            .Select(item => item.CesadoProcesoID)
            .ToListAsync(cancellationToken);
        var result = await query;
        return result;
    }

    public async Task<CesesAutoSyncResultDto> RunAsync(CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
        {
            return new CesesAutoSyncResultDto { Detalle = "La sincronización automática está deshabilitada." };
        }
        if (!await Gate.WaitAsync(0, cancellationToken))
        {
            return new CesesAutoSyncResultDto { Detalle = "Ya hay una sincronización automática en curso." };
        }

        try
        {
            var ids = await SelectEligibleAsync(options.Value.BatchSize, cancellationToken);
            var successes = 0;
            var failures = 0;
            var maxParallelism = Math.Clamp(options.Value.MaxParallelism, 1, 4);
            using var parallel = new SemaphoreSlim(maxParallelism, maxParallelism);

            var tasks = ids.Select(async id =>
            {
                await parallel.WaitAsync(cancellationToken);
                try
                {
                    await activos.VerifyAsync(id, cancellationToken);
                    Interlocked.Increment(ref successes);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    Interlocked.Increment(ref failures);
                }
                finally
                {
                    parallel.Release();
                }
            });
            await Task.WhenAll(tasks);

            return new CesesAutoSyncResultDto
            {
                Elegibles = ids.Count,
                Procesados = successes + failures,
                Exitosos = successes,
                Fallidos = failures,
                Detalle = $"Lote de {ids.Count}; exitosos {successes}; fallidos {failures}."
            };
        }
        finally
        {
            Gate.Release();
        }
    }
}
