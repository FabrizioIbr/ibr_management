using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Domain.Entities;

namespace Ibr.Application.External.Ceses;

/// <summary>
/// Proyección deliberadamente restrictiva desde el detalle interno hacia el contrato público.
/// Solo selecciona campos autorizados; no serializa entidades ni expone IDs internos.
/// </summary>
public static class CeseSeguimientoPublicoMapper
{
    public static CeseSeguimientoPublicoDto Map(
        CesadoExpedienteDetalleDto detalle,
        LiberacionEvaluacionDto? liberacion = null)
    {
        var solicitudes = detalle.Solicitudes
            .Where(EsSolicitudPublicaRelevante)
            .OrderBy(solicitud => solicitud.FechaHoraSolicitud ?? DateTime.MinValue)
            .Select(solicitud => new SolicitudPublicaDto
            {
                Referencia = solicitud.NroSolicitud ?? "Solicitud de devolución",
                Tipo = CeseSeguimientoPublicoCatalogo.TituloSolicitud(solicitud.TipoSolicitud, solicitud.DetalleSolicitud),
                Estado = CeseSeguimientoPublicoCatalogo.MensajeSolicitud(solicitud.EstadoGeneral),
                Finalizada = SolicitudEstadoCatalogo.EsFinal(solicitud.EstadoGeneral),
                ActualizadaEl = solicitud.UltimaConsultaZohoEl,
                Etapas = solicitud.Historial
                    .Where(evento => evento.EsPublico && !string.IsNullOrWhiteSpace(evento.MensajePublico))
                    .OrderBy(evento => evento.FechaEstado)
                    .Select(evento => new EtapaPublicaDto
                    {
                        Titulo = CeseSeguimientoPublicoCatalogo.MensajeSolicitud(evento.Estado),
                        Mensaje = MensajeDistinto(CeseSeguimientoPublicoCatalogo.MensajeSolicitud(evento.Estado), evento.MensajePublico),
                        Fecha = evento.FechaEstado,
                        Completada = true
                    })
                    .ToList()
            })
            .ToList();

        var equipos = detalle.Activos.Select(activo => new EquipoPublicoDto
        {
            Tipo = activo.TipoActivo,
            Estado = CeseSeguimientoPublicoCatalogo.EstadoEquipo(activo.EstadoActivo),
            FechaDevolucion = string.Equals(activo.EstadoActivo, ZohoKardexEstado.Desasignado, StringComparison.OrdinalIgnoreCase)
                ? activo.FechaDesasignacion
                : null
        }).ToList();

        return new CeseSeguimientoPublicoDto
        {
            NombreExtrabajador = detalle.EmpleadoNombre ?? "Extrabajador",
            Empresa = detalle.CompanyName ?? "iBr",
            FechaCese = detalle.FechaCese,
            UltimaActualizacion = UltimaActualizacion(detalle),
            EstadoActual = CeseSeguimientoPublicoCatalogo.EstadoActual(detalle.EstadoVerificacionActivos),
            Avance = ConstruirAvance(detalle, solicitudes, equipos),
            Solicitudes = solicitudes,
            Equipos = equipos,
            Liquidacion = new LiquidacionPublicaDto
            {
                Corresponde = detalle.Liquidacion,
                EstadoLiberacion = CeseSeguimientoPublicoCatalogo.EstadoLiberacion(
                    detalle.FechaLiberacionAdmin is not null,
                    detalle.EstadoVerificacionActivos,
                    string.Equals(detalle.EstadoVerificacionActivos, CesadoProcesoEstado.SinActivosConfirmados, StringComparison.OrdinalIgnoreCase)
                    && !detalle.Activos.Any()),
                FechaLiberacion = detalle.FechaLiberacionAdmin,
                EstadoPago = CeseSeguimientoPublicoCatalogo.EstadoPago(detalle.FechaPago),
                FechaPago = detalle.FechaPago,
                UltimaActualizacion = UltimaActualizacion(detalle)
            }
        };
    }

    private static IReadOnlyList<AvanceEtapaDto> ConstruirAvance(
        CesadoExpedienteDetalleDto detalle,
        IReadOnlyList<SolicitudPublicaDto> solicitudes,
        IReadOnlyList<EquipoPublicoDto> equipos)
    {
        var etapas = new List<AvanceEtapaDto>
        {
            new()
            {
                Titulo = "Cese registrado",
                Estado = detalle.FechaCese is null ? "Pendiente" : "Completado",
                Fecha = detalle.FechaCese
            }
        };

        if (equipos.Count > 0 || solicitudes.Count > 0)
        {
            var equiposPendientes = equipos.Any(equipo =>
                !string.Equals(equipo.Estado, "Devuelto", StringComparison.OrdinalIgnoreCase));
            var solicitudesAbiertas = solicitudes.Any(solicitud => !solicitud.Finalizada);
            var completada = !equiposPendientes && !solicitudesAbiertas;
            var fechaDevolucion = equipos
                .Where(equipo => equipo.FechaDevolucion is not null)
                .Select(equipo => equipo.FechaDevolucion)
                .OrderByDescending(fecha => fecha)
                .FirstOrDefault()
                ?? solicitudes.SelectMany(solicitud => solicitud.Etapas)
                    .Where(etapa => etapa.Fecha is not null)
                    .Select(etapa => (DateOnly?)etapa.Fecha!.Value.PeruDate())
                    .OrderByDescending(fecha => fecha)
                    .FirstOrDefault();

            etapas.Add(new AvanceEtapaDto
            {
                Titulo = "Devolución de equipos",
                Estado = completada ? "Completado" : "En proceso",
                Fecha = fechaDevolucion
            });
        }

        var liberado = detalle.FechaLiberacionAdmin is not null
                       || string.Equals(detalle.EstadoVerificacionActivos, CesadoProcesoEstado.Liberado, StringComparison.OrdinalIgnoreCase);
        etapas.Add(new AvanceEtapaDto
        {
            Titulo = "Liberación administrativa",
            Estado = liberado ? "Completado" : "Pendiente",
            Fecha = detalle.FechaLiberacionAdmin
        });

        if (detalle.Liquidacion == true)
        {
            etapas.Add(new AvanceEtapaDto
            {
                Titulo = "Pago de liquidación",
                Estado = detalle.FechaPago is not null ? "Completado" : "Pendiente",
                Fecha = detalle.FechaPago
            });
        }

        return etapas;
    }

    private static DateTime? UltimaActualizacion(CesadoExpedienteDetalleDto detalle)
    {
        var marcas = new List<DateTime?>();
        marcas.Add(detalle.ActualizadoEl);
        marcas.Add(detalle.FechaVerificacionActivos);
        marcas.Add(detalle.FechaVerificacionBUK);
        marcas.AddRange(detalle.Solicitudes.Select(solicitud => solicitud.UltimaConsultaZohoEl));
        marcas.AddRange(detalle.Historial.Select(evento => (DateTime?)evento.FechaEvento));
        return marcas.Where(marca => marca is not null).Max();
    }

    private static bool EsSolicitudPublicaRelevante(TrasladoActivoDto solicitud)
    {
        if (!SolicitudEstadoCatalogo.EsRelevante(solicitud.EstadoGeneral)) return false;

        // Toda solicitud aún abierta y relevante se conserva.
        if (!SolicitudEstadoCatalogo.EsFinal(solicitud.EstadoGeneral)) return true;

        // Las asignaciones históricas por contratación no pertenecen a la devolución pública.
        var texto = $"{solicitud.TipoSolicitud} {solicitud.DetalleSolicitud}".ToUpperInvariant();
        var mencionaDevolucion = texto.Contains("DESASIGNACION", StringComparison.Ordinal)
                                 || texto.Contains("DEVOLUCION", StringComparison.Ordinal)
                                 || texto.Contains("CAMBIO", StringComparison.Ordinal)
                                 || texto.Contains("CESE", StringComparison.Ordinal);
        var soloAsignacion = texto.Contains("ASIGNACION", StringComparison.Ordinal) && !mencionaDevolucion;
        return !soloAsignacion;
    }

    private static string MensajeDistinto(string titulo, string? mensaje) =>
        string.IsNullOrWhiteSpace(mensaje) || string.Equals(mensaje.Trim(), titulo.Trim(), StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : mensaje.Trim();
}
