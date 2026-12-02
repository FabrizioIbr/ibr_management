using System.Collections.Concurrent;
using Ibr.Application.Auth;
using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Ceses;

/// <summary>
/// Verifica los activos del expediente contra el Kardex y las solicitudes. Un Kardex inexistente
/// o vacío no demuestra ausencia: se registra como "Sin evidencia". Un error de Zoho tampoco
/// borra la evidencia previa.
/// </summary>
internal sealed class ActivoVerificacionService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IZohoKardexSyncService kardexSync,
    IZohoTrasladoSyncService trasladoSync,
    TimeProvider clock,
    IImpersonationWriteGuard? writeGuard) : IActivoVerificacionService
{
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> Running = new();

    public async Task<VerificacionActivosResultDto> VerifyAsync(
        int cesadoProcesoId,
        CancellationToken cancellationToken = default)
    {
        var gate = Running.GetOrAdd(cesadoProcesoId, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, cancellationToken))
        {
            throw new InvalidOperationException("Ya hay una verificación de activos en curso para este expediente.");
        }

        try
        {
            return await VerifyCoreAsync(cesadoProcesoId, cancellationToken);
        }
        finally
        {
            gate.Release();
            if (gate.CurrentCount == 1) Running.TryRemove(cesadoProcesoId, out _);
        }
    }

    private async Task<VerificacionActivosResultDto> VerifyCoreAsync(
        int cesadoProcesoId,
        CancellationToken cancellationToken)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);

        string? document;
        string currentState;
        bool currentVerified;
        await using (var readDb = await dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            var header = await readDb.CesadoProcesos.AsNoTracking()
                .Include(item => item.Employee)
                .FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
                ?? throw new InvalidOperationException("El expediente no existe.");
            if (!header.SeguimientoActivo || string.Equals(header.EstadoGeneral, CesadoProcesoEstado.Anulado, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("El expediente está desactivado o anulado.");
            }

            document = CesesEvaluador.NormalizeDocument(header.Employee.DocumentNumber);
            currentState = header.EstadoVerificacionActivos;
            currentVerified = header.TieneActivoVerificado == true;
        }

        if (string.IsNullOrWhiteSpace(document))
        {
            return new VerificacionActivosResultDto
            {
                CesadoProcesoID = cesadoProcesoId,
                EstadoVerificacion = CesadoProcesoEstado.SinEvidencia,
                TieneActivoVerificado = false,
                Observaciones = ["El empleado no tiene documento registrado; no se puede consultar Zoho."]
            };
        }

        var kardexResult = await kardexSync.SyncByDocumentAsync(document, cancellationToken);
        var solicitudResult = await trasladoSync.SyncByDocumentAsync(document, cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var cesado = await db.CesadoProcesos
            .Include(item => item.Employee)
            .Include(item => item.Activos)
            .FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
            ?? throw new InvalidOperationException("El expediente no existe.");

        var kardexes = await db.ZohoKardexes.AsNoTracking()
            .Include(item => item.Detalles)
            .Where(item => item.DocumentNumber == document)
            .ToListAsync(cancellationToken);
        var solicitudes = await db.TrasladosActivos.AsNoTracking()
            .Where(item => item.NumeroDocumento == document)
            .ToListAsync(cancellationToken);

        var evaluation = CesesEvaluador.EvaluarActivos(
            cesado,
            kardexes,
            solicitudes,
            !kardexResult.Exito,
            kardexResult.Error,
            !solicitudResult.Exito,
            solicitudResult.Error,
            currentState,
            currentVerified);

        if (evaluation.ConsultaFallidaSinEvidencia)
        {
            return new VerificacionActivosResultDto
            {
                CesadoProcesoID = cesadoProcesoId,
                EstadoVerificacion = evaluation.Estado,
                TieneActivoVerificado = evaluation.TieneActivoVerificado,
                TieneActivoEmpresa = evaluation.TieneActivoEmpresa,
                Discrepancias = evaluation.Discrepancias,
                Observaciones = evaluation.Observaciones
            };
        }

        var previousState = cesado.EstadoVerificacionActivos;
        var previousObservation = cesado.ObservacionVerificacion;
        var newObservation = string.Join(" ", evaluation.Observaciones.Concat(evaluation.Discrepancias));
        var hasOperationalChange = !string.Equals(previousState, evaluation.Estado, StringComparison.OrdinalIgnoreCase)
                                   || !string.Equals(previousObservation, newObservation, StringComparison.Ordinal);
        cesado.EstadoVerificacionActivos = evaluation.Estado;
        cesado.TieneActivoVerificado = evaluation.TieneActivoVerificado;
        cesado.FechaVerificacionActivos = clock.UtcStamp();
        cesado.VerificadoActivosPor = "Sistema";
        cesado.ObservacionVerificacion = newObservation;
        if (string.Equals(previousState, CesadoProcesoEstado.SinVerificar, StringComparison.OrdinalIgnoreCase))
        {
            cesado.EstadoGeneral = evaluation.Estado == CesadoProcesoEstado.Discrepancia
                ? CesadoProcesoEstado.Observado
                : CesadoProcesoEstado.EnVerificacion;
        }
        else if (evaluation.Estado == CesadoProcesoEstado.Discrepancia
                 && !string.Equals(cesado.EstadoGeneral, CesadoProcesoEstado.Cerrado, StringComparison.OrdinalIgnoreCase))
        {
            cesado.EstadoGeneral = CesadoProcesoEstado.Observado;
        }

        cesado.ActualizadoEl = clock.UtcStamp();
        cesado.ActualizadoPor = "Sistema";

        await UpsertEvidenciasAsync(db, cesado, evaluation.DetallesRelevantes, evaluation.Estado, cancellationToken);
        if (hasOperationalChange)
        {
            await CesesHistorialWriter.AddAsync(
                db, cesado.CesadoProcesoID, TipoEventoCatalogo.VerificacionActivos, "EstadoVerificacionActivos",
                previousState, evaluation.Estado, previousState, evaluation.Estado, cesado.ObservacionVerificacion,
                CesadoProcesoHistorialOrigen.Zoho, "Sistema", clock.UtcStamp(),
                "Hemos verificado tus activos.", true, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);

        return new VerificacionActivosResultDto
        {
            CesadoProcesoID = cesado.CesadoProcesoID,
            EstadoVerificacion = evaluation.Estado,
            TieneActivoVerificado = evaluation.TieneActivoVerificado,
            TieneActivoEmpresa = evaluation.TieneActivoEmpresa,
            ActivosTotal = evaluation.ActivosTotal,
            ActivosPendientes = evaluation.ActivosPendientes,
            ActivosDesasignados = evaluation.ActivosDesasignados,
            KardexTotal = evaluation.KardexTotal,
            SolicitudesTotal = evaluation.SolicitudesTotal,
            Discrepancias = evaluation.Discrepancias,
            Observaciones = evaluation.Observaciones
        };
    }

    private async Task UpsertEvidenciasAsync(
        IbrDbContext db,
        CesadoProceso cesado,
        IReadOnlyList<ZohoKardexDetalle> details,
        string overallState,
        CancellationToken cancellationToken)
    {
        var existing = await db.CesadoProcesoActivos
            .Where(item => item.CesadoProcesoID == cesado.CesadoProcesoID)
            .ToListAsync(cancellationToken);
        var now = clock.UtcStamp();

        foreach (var detail in details)
        {
            var item = existing.FirstOrDefault(evidence => evidence.ZohoKardexDetalleID == detail.ZohoKardexDetalleID);
            if (item is null)
            {
                item = new CesadoProcesoActivo
                {
                    CesadoProcesoID = cesado.CesadoProcesoID,
                    ZohoKardexID = detail.ZohoKardexID,
                    ZohoKardexDetalleID = detail.ZohoKardexDetalleID,
                    CreadoEl = now,
                    CreadoPor = "Sistema"
                };
                db.CesadoProcesoActivos.Add(item);
            }

            item.EvidenciaClave = CesesClaves.EvidenciaClave(
                cesado.CesadoProcesoID, OrigenEvidenciaCatalogo.Kardex,
                detail.ZohoKardexDetalleID.ToString(), detail.TipoActivo, detail.IdentificadorActivo,
                detail.FechaAsignacion, detail.FechaDesasignacion);
            item.TipoActivo = detail.TipoActivo;
            item.IdentificadorActivo = detail.IdentificadorActivo;
            item.NumeroSerie = detail.NumeroSerie;
            item.EstadoActivo = detail.EstatusActivo;
            item.FechaAsignacion = detail.FechaAsignacion;
            item.FechaDesasignacion = detail.FechaDesasignacion;
            item.OrigenEvidencia = OrigenEvidenciaCatalogo.Kardex;
            item.EstadoVerificacion = CesesEvaluador.EstadoVerificacionActivo(detail.EstatusActivo, overallState);
            item.RequiereDevolucion = CesesEvaluador.EsAsignado(detail.EstatusActivo) ? true : null;
            item.ObservacionInterna = detail.Observaciones;
            item.ActualizadoEl = now;
            item.ActualizadoPor = "Sistema";
        }

        var currentIds = details
            .Select(detail => detail.ZohoKardexDetalleID)
            .Where(id => id != 0)
            .ToHashSet();
        var stale = existing
            .Where(evidence => evidence.ZohoKardexDetalleID is not { } id || !currentIds.Contains(id))
            .ToList();
        if (stale.Count > 0) db.CesadoProcesoActivos.RemoveRange(stale);
    }
}
