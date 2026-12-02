using System.Globalization;
using Ibr.Application.Auth;
using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Ceses;

/// <summary>
/// Persiste el Kardex de Zoho de forma idempotente. No elimina registros previos si una respuesta
/// llega incompleta: solo inserta/actualiza lo que vino y registra los cambios efectivos.
/// </summary>
internal sealed class ZohoKardexSyncService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IZohoKardexReader reader,
    TimeProvider clock,
    IImpersonationWriteGuard? writeGuard,
    ILogger<ZohoKardexSyncService> logger) : IZohoKardexSyncService
{
    public async Task<SincronizacionResultDto> SyncByDocumentAsync(
        string documentNumber,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);

        var normalized = NormalizeDocument(documentNumber);
        var now = clock.UtcStamp();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return new SincronizacionResultDto { Exito = false, Error = "Documento vacío." };
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var log = await StartLogAsync(db, ZohoSyncModulo.Kardex, normalized, now, cancellationToken);

        try
        {
            var kardexes = await reader.SearchKardexAsync(normalized, cancellationToken);
            var employeeId = await ResolveEmployeeIdAsync(db, normalized, cancellationToken);
            var inserted = 0;
            var updated = 0;
            var omitted = 0;

            foreach (var source in kardexes)
            {
                var hash = HashKardex(source);
                var existing = await db.ZohoKardexes
                    .Include(item => item.Detalles)
                    .FirstOrDefaultAsync(item => item.ZohoRecordId == source.ZohoRecordId, cancellationToken);

                if (existing is null)
                {
                    existing = new ZohoKardex
                    {
                        ZohoRecordId = source.ZohoRecordId,
                        DocumentNumber = normalized,
                        EmployeeID = employeeId,
                        CreadoEl = now
                    };
                    ApplyKardex(existing, source, hash, now);
                    db.ZohoKardexes.Add(existing);
                    await db.SaveChangesAsync(cancellationToken);
                    await UpsertDetallesAsync(db, existing, source, now, cancellationToken);
                    inserted++;
                    continue;
                }

                var changed = !string.Equals(existing.HashOrigen, hash, StringComparison.OrdinalIgnoreCase);
                if (changed)
                {
                    AddKardexEvents(db, existing, source, now);
                    ApplyKardex(existing, source, hash, now);
                    updated++;
                }
                else
                {
                    omitted++;
                }

                await UpsertDetallesAsync(db, existing, source, now, cancellationToken);
                existing.UltimaConsultaZohoEl = now;
                existing.UltimaConsultaOk = true;
                await db.SaveChangesAsync(cancellationToken);
            }

            await FinishLogAsync(db, log, true, null,
                $"Kardex leídos: {kardexes.Count}; insertados: {inserted}; actualizados: {updated}; omitidos: {omitted}.",
                now, cancellationToken);
            await TouchEstadoAsync(db, ZohoSyncModulo.Kardex, now, null, cancellationToken);

            return new SincronizacionResultDto
            {
                Leidos = kardexes.Count,
                Insertados = inserted,
                Actualizados = updated,
                Omitidos = omitted,
                Exito = true,
                Detalle = $"Kardex sincronizados para el documento {normalized}."
            };
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "No se pudo sincronizar el Kardex del documento {Documento}.", normalized);
            await FinishLogAsync(db, log, false, exception.Message, null, now, CancellationToken.None);
            await TouchEstadoAsync(db, ZohoSyncModulo.Kardex, now, exception.Message, CancellationToken.None);
            return new SincronizacionResultDto { Exito = false, Error = exception.Message };
        }
    }

    private async Task UpsertDetallesAsync(
        IbrDbContext db,
        ZohoKardex kardex,
        ZohoKardexDto source,
        DateTime now,
        CancellationToken cancellationToken)
    {
        foreach (var detailSource in source.Detalles)
        {
            var hash = HashDetalle(detailSource);
            var detail = kardex.Detalles.FirstOrDefault(item =>
                string.Equals(item.ZohoDetalleRecordId, detailSource.ZohoDetalleRecordId, StringComparison.Ordinal));
            if (detail is null)
            {
                detail = new ZohoKardexDetalle
                {
                    ZohoKardexID = kardex.ZohoKardexID,
                    ZohoDetalleRecordId = detailSource.ZohoDetalleRecordId,
                    CreadoEl = now
                };
                ApplyDetalle(detail, detailSource, hash, now);
                kardex.Detalles.Add(detail);
                db.ZohoKardexHistoriales.Add(BuildDetailEvent(db, kardex, detail, null, detailSource, now));
                continue;
            }

            if (string.Equals(detail.HashOrigen, hash, StringComparison.OrdinalIgnoreCase)) continue;
            db.ZohoKardexHistoriales.Add(BuildDetailEvent(db, kardex, detail, detail.EstatusActivo, detailSource, now));
            ApplyDetalle(detail, detailSource, hash, now);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private ZohoKardexHistorial BuildDetailEvent(
        IbrDbContext db,
        ZohoKardex kardex,
        ZohoKardexDetalle detail,
        string? previousStatus,
        ZohoKardexDetalleDto source,
        DateTime now)
    {
        var fecha = source.ModifiedTime ?? detail.ModifiedTime ?? now;
        var newStatus = NormalizeEstado(source.EstatusActivo);
        var eventKey = CesesClaves.EventoClave(
            "KardexDetalle",
            detail.ZohoDetalleRecordId,
            "CambioEstado",
            fecha,
            previousStatus,
            newStatus,
            source.FechaAsignacion,
            source.FechaDesasignacion);
        return new ZohoKardexHistorial
        {
            ZohoKardexID = kardex.ZohoKardexID,
            ZohoKardexDetalleID = detail.ZohoKardexDetalleID == 0 ? null : detail.ZohoKardexDetalleID,
            Detalle = detail,
            EventoClave = eventKey,
            TipoEvento = TipoEventoCatalogo.CambioEstado,
            Campo = "EstatusActivo",
            ValorAnterior = previousStatus,
            ValorNuevo = newStatus,
            FechaEvento = fecha,
            OrigenFecha = "Zoho",
            EsPublico = true,
            MensajePublico = MensajeActivo(newStatus),
            DetectadoEl = now
        };
    }

    private static void AddKardexEvents(IbrDbContext db, ZohoKardex kardex, ZohoKardexDto source, DateTime now)
    {
        AddHeaderEvent(db, kardex, "EstatusAtencion", kardex.EstatusAtencion, source.EstatusAtencion, now);
        AddHeaderEvent(db, kardex, "ValidacionFinanzas", kardex.ValidacionFinanzas, source.ValidacionFinanzas, now);
        AddHeaderEvent(db, kardex, "EstatusGeneralTrabajador", kardex.EstatusGeneralTrabajador, source.EstatusGeneralTrabajador, now);
    }

    private static void AddHeaderEvent(IbrDbContext db, ZohoKardex kardex, string campo, string? anterior, string? nuevo, DateTime now)
    {
        if (string.Equals(anterior, nuevo, StringComparison.OrdinalIgnoreCase)) return;
        db.ZohoKardexHistoriales.Add(new ZohoKardexHistorial
        {
            ZohoKardexID = kardex.ZohoKardexID,
            EventoClave = CesesClaves.EventoClave("Kardex", kardex.ZohoRecordId, TipoEventoCatalogo.CambioEstado, now, campo, anterior, nuevo),
            TipoEvento = TipoEventoCatalogo.CambioEstado,
            Campo = campo,
            ValorAnterior = anterior,
            ValorNuevo = nuevo,
            FechaEvento = now,
            OrigenFecha = "Local",
            EsPublico = false,
            DetectadoEl = now
        });
    }

    private static void ApplyKardex(ZohoKardex target, ZohoKardexDto source, string hash, DateTime now)
    {
        target.DocumentNumber = NormalizeDocument(source.DocumentNumber);
        target.DocumentType = source.DocumentType;
        target.NombreCompleto = source.NombreCompleto;
        target.EstatusTrabajador = source.EstatusTrabajador;
        target.EstatusAtencion = source.EstatusAtencion;
        target.EstatusGeneralTrabajador = source.EstatusGeneralTrabajador;
        target.ValidacionFinanzas = source.ValidacionFinanzas;
        target.AsignadoEn = source.AsignadoEn;
        target.AsignadoEnSede = source.AsignadoEnSede;
        target.AsignadoEnDomicilio = source.AsignadoEnDomicilio;
        target.Sede = source.Sede;
        target.Linea = source.Linea;
        target.Departamento = source.Departamento;
        target.DetalleSolicitud = source.DetalleSolicitud;
        target.EstadoTI = source.EstadoTI;
        target.FechaIngreso = source.FechaIngreso;
        target.FechaCese = source.FechaCese;
        target.FechaLiberacionLiquidacion = source.FechaLiberacionLiquidacion;
        target.FechaRecepcionDocumento = source.FechaRecepcionDocumento;
        target.FechaRegistro = source.FechaRegistro;
        target.FechaNuevaSolicitud = source.FechaNuevaSolicitud;
        target.Correlativo = source.Correlativo;
        target.SolicitudReferencia = source.SolicitudReferencia;
        target.ValorActivoSoles = source.ValorActivoSoles;
        target.ZohoLastActivityTime = source.ZohoLastActivityTime;
        target.HashOrigen = hash;
        target.UltimaConsultaZohoEl = now;
        target.UltimaConsultaOk = true;
        target.ActualizadoEl = now;
    }

    private static void ApplyDetalle(ZohoKardexDetalle target, ZohoKardexDetalleDto source, string hash, DateTime now)
    {
        target.TipoActivo = source.TipoActivo;
        target.IdentificadorActivo = source.IdentificadorActivo;
        target.NumeroSerie = source.NumeroSerie;
        target.EstatusActivo = NormalizeEstado(source.EstatusActivo);
        target.FechaAsignacion = source.FechaAsignacion;
        target.FechaDesasignacion = source.FechaDesasignacion;
        target.AsignacionEn = source.AsignacionEn;
        target.Observaciones = source.Observaciones;
        target.CreatedTime = source.CreatedTime;
        target.ModifiedTime = source.ModifiedTime;
        target.HashOrigen = hash;
        target.ActualizadoEl = now;
    }

    private static string HashKardex(ZohoKardexDto source)
    {
        var details = string.Join(";", source.Detalles
            .OrderBy(item => item.ZohoDetalleRecordId, StringComparer.Ordinal)
            .Select(item => string.Join(":", item.ZohoDetalleRecordId, item.TipoActivo, item.IdentificadorActivo, item.EstatusActivo, item.FechaAsignacion, item.FechaDesasignacion, item.ModifiedTime)));
        return CesesClaves.Sha256(
            "Kardex", source.ZohoRecordId, NormalizeDocument(source.DocumentNumber), source.EstatusTrabajador,
            source.EstatusAtencion, source.EstatusGeneralTrabajador, source.ValidacionFinanzas,
            source.AsignadoEn, source.FechaIngreso, source.FechaCese, source.ZohoLastActivityTime, details);
    }

    private static string HashDetalle(ZohoKardexDetalleDto source) =>
        CesesClaves.Sha256(
            "KardexDetalle", source.ZohoDetalleRecordId, source.TipoActivo, source.IdentificadorActivo,
            source.NumeroSerie, source.EstatusActivo, source.FechaAsignacion, source.FechaDesasignacion,
            source.AsignacionEn, source.ModifiedTime);

    private static string NormalizeEstado(string? value)
    {
        var normalized = value?.Trim().ToUpperInvariant() ?? string.Empty;
        return normalized switch
        {
            "ASIGNADO" => ZohoKardexEstado.Asignado,
            "ASIGNADO TEMPORAL" => ZohoKardexEstado.AsignadoTemporal,
            "DESASIGNADO" => ZohoKardexEstado.Desasignado,
            "DESASIGNADO TEMPORAL" => ZohoKardexEstado.DesasignadoTemporal,
            "BAJA" => ZohoKardexEstado.Baja,
            "CAMBIO" => ZohoKardexEstado.Cambio,
            _ => ZohoKardexEstado.Desconocido
        };
    }

    private static string MensajeActivo(string estado) => estado switch
    {
        ZohoKardexEstado.Asignado or ZohoKardexEstado.AsignadoTemporal => "Tienes un equipo asignado.",
        ZohoKardexEstado.Desasignado => "Registramos la devolución de tu equipo.",
        ZohoKardexEstado.DesasignadoTemporal => "Tu equipo tiene una desasignación temporal en revisión.",
        _ => "Estamos revisando el estado de tus equipos."
    };

    private async Task<int?> ResolveEmployeeIdAsync(IbrDbContext db, string normalized, CancellationToken cancellationToken)
    {
        var candidates = await db.Employees.AsNoTracking()
            .Where(employee => employee.DocumentNumber == normalized)
            .Select(employee => new { employee.EmployeeId, employee.Status, employee.HireDate })
            .ToListAsync(cancellationToken);
        return candidates.FirstOrDefault(item => string.Equals(item.Status, "activo", StringComparison.OrdinalIgnoreCase))?.EmployeeId
               ?? candidates.OrderByDescending(item => item.HireDate).FirstOrDefault()?.EmployeeId;
    }

    private static async Task<ZohoSyncLog> StartLogAsync(
        IbrDbContext db,
        string modulo,
        string documento,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var log = new ZohoSyncLog
        {
            Modulo = modulo,
            Modo = ZohoSyncModo.Documento,
            Documento = documento,
            IniciadoEl = now
        };
        db.ZohoSyncLogs.Add(log);
        await db.SaveChangesAsync(cancellationToken);
        return log;
    }

    private static async Task FinishLogAsync(
        IbrDbContext db,
        ZohoSyncLog log,
        bool success,
        string? error,
        string? detail,
        DateTime now,
        CancellationToken cancellationToken)
    {
        log.FinalizadoEl = now;
        log.Exito = success;
        log.Error = error;
        log.Detalle = detail;
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task TouchEstadoAsync(
        IbrDbContext db,
        string modulo,
        DateTime now,
        string? error,
        CancellationToken cancellationToken)
    {
        var estado = await db.ZohoSyncEstados.FirstOrDefaultAsync(item => item.Modulo == modulo, cancellationToken);
        if (estado is null)
        {
            estado = new ZohoSyncEstado { Modulo = modulo };
            db.ZohoSyncEstados.Add(estado);
        }

        estado.UltimaCorridaOkEl = error is null ? now : estado.UltimaCorridaOkEl;
        estado.UltimoError = error;
        estado.CursorCampo = "Documento";
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string NormalizeDocument(string? value) =>
        new string((value ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());
}
