using Ibr.Application.Auth;
using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Ceses;

/// <summary>
/// Sincroniza las solicitudes de Zoho (SOLICITUD_FINANZAS) por documento. Asocia cada solicitud al
/// expediente cuando la evidencia es inequívoca; si hay ambigüedad, deja CesadoID NULL y lo reporta.
/// </summary>
internal sealed class ZohoTrasladoSyncService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IZohoKardexReader reader,
    TimeProvider clock,
    IImpersonationWriteGuard? writeGuard,
    ILogger<ZohoTrasladoSyncService> logger) : IZohoTrasladoSyncService
{
    private const int DiasMargenAntesIngreso = 4;
    private const int DiasMargenDespuesCese = 120;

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
        var log = await StartLogAsync(db, ZohoSyncModulo.Solicitudes, normalized, now, cancellationToken);

        try
        {
            var solicitudes = await reader.SearchSolicitudesAsync(normalized, cancellationToken);
            var employeeIds = await db.Employees.AsNoTracking()
                .Where(employee => employee.DocumentNumber == normalized)
                .Select(employee => employee.EmployeeId)
                .ToListAsync(cancellationToken);

            var inserted = 0;
            var updated = 0;
            var omitted = 0;
            var ambiguas = 0;

            foreach (var source in solicitudes)
            {
                var hash = HashSolicitud(source);
                var existing = await db.TrasladosActivos
                    .FirstOrDefaultAsync(item => item.ZohoRecordId == source.ZohoRecordId, cancellationToken);
                var kardexId = await ResolveKardexIdAsync(db, source.ZohoKardexRecordId, cancellationToken);
                var cesadoId = await ResolveCesadoIdAsync(db, source, employeeIds, cancellationToken);
                if (cesadoId is null && employeeIds.Count > 0) ambiguas++;

                if (existing is null)
                {
                    existing = new TrasladoActivos
                    {
                        ZohoRecordId = source.ZohoRecordId,
                        CreadoEl = now
                    };
                    ApplyTraslado(existing, source, normalized, kardexId, cesadoId, hash, now);
                    db.TrasladosActivos.Add(existing);
                    await db.SaveChangesAsync(cancellationToken);
                    await AddHistorialAsync(db, existing, source, now, cancellationToken);
                    inserted++;
                    continue;
                }

                var stateChanged = !string.Equals(existing.EstadoGeneral, source.EstadoGeneral, StringComparison.OrdinalIgnoreCase);
                if (!string.Equals(existing.HashOrigen, hash, StringComparison.OrdinalIgnoreCase))
                {
                    if (stateChanged)
                    {
                        await AddHistorialAsync(db, existing, source, now, cancellationToken);
                    }

                    ApplyTraslado(existing, source, normalized, kardexId, cesadoId ?? existing.CesadoID, hash, now);
                    updated++;
                }
                else
                {
                    omitted++;
                }

                existing.UltimaConsultaZohoEl = now;
                existing.UltimaConsultaOk = true;
                await db.SaveChangesAsync(cancellationToken);
            }

            var detail = $"Solicitudes leídas: {solicitudes.Count}; insertadas: {inserted}; actualizadas: {updated}; " +
                         $"omitidas: {omitted}; sin asociación inequívoca: {ambiguas}.";
            await FinishLogAsync(db, log, true, null, detail, now, cancellationToken);
            await TouchEstadoAsync(db, ZohoSyncModulo.Solicitudes, now, null, cancellationToken);

            return new SincronizacionResultDto
            {
                Leidos = solicitudes.Count,
                Insertados = inserted,
                Actualizados = updated,
                Omitidos = omitted,
                Exito = true,
                Detalle = detail
            };
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "No se pudieron sincronizar las solicitudes del documento {Documento}.", normalized);
            await FinishLogAsync(db, log, false, exception.Message, null, now, CancellationToken.None);
            await TouchEstadoAsync(db, ZohoSyncModulo.Solicitudes, now, exception.Message, CancellationToken.None);
            return new SincronizacionResultDto { Exito = false, Error = exception.Message };
        }
    }

    private async Task<int?> ResolveKardexIdAsync(IbrDbContext db, string? zohoRecordId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(zohoRecordId)) return null;
        return await db.ZohoKardexes.AsNoTracking()
            .Where(item => item.ZohoRecordId == zohoRecordId)
            .Select(item => (int?)item.ZohoKardexID)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<int?> ResolveCesadoIdAsync(
        IbrDbContext db,
        TrasladoZohoDto source,
        IReadOnlyCollection<int> employeeIds,
        CancellationToken cancellationToken)
    {
        if (employeeIds.Count == 0) return null;

        var expedientes = await db.CesadoProcesos.AsNoTracking()
            .Where(item => employeeIds.Contains(item.EmployeeID)
                           && item.FechaIngreso != null
                           && item.FechaCese != null
                           && item.SeguimientoActivo)
            .Select(item => new
            {
                item.CesadoProcesoID,
                item.EmployeeID,
                item.FechaIngreso,
                item.FechaCese,
                item.VinculoLaboralId
            })
            .ToListAsync(cancellationToken);
        if (expedientes.Count == 0) return null;

        // Coincidencia explícita por fecha de cese informada en la solicitud.
        if (source.FechaCese is { } fechaCeseSolicitud)
        {
            var exact = expedientes
                .Where(item => item.FechaCese == fechaCeseSolicitud)
                .Select(item => item.CesadoProcesoID)
                .Distinct()
                .ToList();
            if (exact.Count == 1) return exact[0];
            if (exact.Count > 1) return null;
        }

        var fechaSolicitud = source.FechaHoraSolicitud is { } solicitud
            ? PeruTime.PeruDate(solicitud)
            : (DateOnly?)null;
        if (fechaSolicitud is null) return null;

        var candidates = expedientes
            .Where(item =>
                item.FechaIngreso!.Value.AddDays(-DiasMargenAntesIngreso) <= fechaSolicitud.Value
                && item.FechaCese!.Value.AddDays(DiasMargenDespuesCese) >= fechaSolicitud.Value)
            .Select(item => item.CesadoProcesoID)
            .Distinct()
            .ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    private static async Task AddHistorialAsync(
        IbrDbContext db,
        TrasladoActivos traslado,
        TrasladoZohoDto source,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var estado = string.IsNullOrWhiteSpace(source.EstadoGeneral) ? "DESCONOCIDO" : source.EstadoGeneral.Trim().ToUpperInvariant();
        var fechaEstado = source.FechaHoraAtencion ?? source.FechaHoraSolicitud ?? source.ZohoLastActivityTime ?? now;
        var exists = await db.TrasladoActivosHistoriales.AnyAsync(item =>
                item.TrasladoID == traslado.TrasladoID
                && item.Estado == estado
                && item.FechaEstado == fechaEstado,
            cancellationToken);
        if (exists) return;

        db.TrasladoActivosHistoriales.Add(new TrasladoActivosHistorial
        {
            TrasladoID = traslado.TrasladoID,
            Estado = estado,
            FechaEstado = fechaEstado,
            OrigenFecha = "Zoho",
            MensajePublico = SolicitudEstadoCatalogo.MensajePublico(estado),
            EsPublico = true,
            MensajeEditado = false,
            DetectadoEl = now
        });
    }

    private static void ApplyTraslado(
        TrasladoActivos target,
        TrasladoZohoDto source,
        string normalizedDocument,
        int? kardexId,
        int? cesadoId,
        string hash,
        DateTime now)
    {
        target.Ticket = source.Ticket;
        target.NroSolicitud = source.NroSolicitud;
        target.Correlativo = source.Correlativo;
        target.TipoSolicitud = source.TipoSolicitud;
        target.DetalleSolicitud = source.DetalleSolicitud;
        target.FechaHoraSolicitud = source.FechaHoraSolicitud;
        target.FechaEstimadaAtencion = source.FechaEstimadaAtencion;
        target.SolicitanteNombre = source.SolicitanteNombre ?? source.NombreCompleto;
        target.SolicitanteCorreo = source.SolicitanteCorreo;
        target.TipoDocumento = source.DocumentType;
        target.NumeroDocumento = normalizedDocument;
        target.NombreCompleto = source.NombreCompleto;
        target.Campania = source.Campania;
        target.UnidadNegocio = source.UnidadNegocio;
        target.Telefono = source.Telefono;
        target.ContactoEmergencia = source.ContactoEmergencia;
        target.Distrito = source.Distrito;
        target.Direccion = source.Direccion;
        target.Referencias = source.Referencias;
        target.EstadoGeneral = string.IsNullOrWhiteSpace(source.EstadoGeneral) ? "DESCONOCIDO" : source.EstadoGeneral.Trim().ToUpperInvariant();
        target.EstadoFecha = source.FechaHoraAtencion ?? source.FechaHoraSolicitud ?? source.ZohoLastActivityTime;
        target.ZohoModifiedTime = null;
        target.CesadoID = cesadoId;
        target.SubtipoSolicitud = source.SubtipoSolicitud;
        target.TipoSolicitudSede = source.TipoSolicitudSede;
        target.EstadoRevision = source.EstadoRevision;
        target.EstadoTI = source.EstadoTI;
        target.ConfirmacionTI = source.ConfirmacionTI;
        target.CasoResuelto = source.CasoResuelto;
        target.MotivoCambio = source.MotivoCambio;
        target.MotivoDesestimiento = source.MotivoDesestimiento;
        target.SedeAsignacion = source.SedeAsignacion;
        target.ParaSerAsignadoEn = source.ParaSerAsignadoEn;
        target.CondicionActivo = source.CondicionActivo;
        target.EquipoAEntregarORecoger = source.EquipoAEntregarORecoger;
        target.OrigenTraslado = source.OrigenTraslado;
        target.DestinoTraslado = source.DestinoTraslado;
        target.BienATrasladar = source.BienATrasladar;
        target.Cantidad = source.Cantidad;
        target.ZohoKardexRecordId = source.ZohoKardexRecordId;
        target.ZohoKardexID = kardexId;
        target.ZohoNumeroSolicitudRecordId = source.ZohoNumeroSolicitudRecordId;
        target.ZohoControlActivoRecordId = source.ZohoControlActivoRecordId;
        target.FechaHoraAtencion = source.FechaHoraAtencion;
        target.FechaHoraDesestimiento = source.FechaHoraDesestimiento;
        target.FechaRechazo = source.FechaRechazo;
        target.FechaCargosATI = source.FechaCargosATI;
        target.FechaCargosAFinanzas = source.FechaCargosAFinanzas;
        target.FechaLiberacionFinanzas = source.FechaLiberacionFinanzas;
        target.FechaCese = source.FechaCese;
        target.FechaIngreso = source.FechaIngreso;
        target.FechaReporteRemuneraciones = source.FechaReporteRemuneraciones;
        target.FechaEnvioMacroRemuneraciones = source.FechaEnvioMacroRemuneraciones;
        target.FechaPagoLiquidacion = source.FechaPagoLiquidacion;
        target.FechaVerificacionInventario = source.FechaVerificacionInventario;
        target.FechaInicialVerificacionKardex = source.FechaInicialVerificacionKardex;
        target.VerificacionInicialKardex = source.VerificacionInicialKardex;
        target.VerificacionInventario = source.VerificacionInventario;
        target.CoordinacionColaborador = source.CoordinacionColaborador;
        target.ZohoLastActivityTime = source.ZohoLastActivityTime;
        target.HashOrigen = hash;
        target.UltimaConsultaZohoEl = now;
        target.UltimaConsultaOk = true;
        target.ActualizadoEl = now;
    }

    private static string HashSolicitud(TrasladoZohoDto source) =>
        CesesClaves.Sha256(
            "Solicitud", source.ZohoRecordId, NormalizeDocument(source.DocumentNumber), source.EstadoGeneral,
            source.TipoSolicitud, source.DetalleSolicitud, source.FechaHoraSolicitud, source.FechaHoraAtencion,
            source.FechaCargosATI, source.FechaCargosAFinanzas, source.EquipoAEntregarORecoger,
            source.ZohoKardexRecordId, source.MotivoCambio, source.MotivoDesestimiento, source.ZohoLastActivityTime);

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
