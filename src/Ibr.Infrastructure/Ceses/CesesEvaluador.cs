using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Domain.Entities;

namespace Ibr.Infrastructure.Ceses;

internal sealed class EvaluacionActivos
{
    public string Estado { get; init; } = string.Empty;
    public bool TieneActivoVerificado { get; init; }
    public bool TieneActivoEmpresa { get; init; }
    public int ActivosTotal { get; init; }
    public int ActivosPendientes { get; init; }
    public int ActivosDesasignados { get; init; }
    public int KardexTotal { get; init; }
    public int SolicitudesTotal { get; init; }
    public IReadOnlyList<ZohoKardexDetalle> DetallesRelevantes { get; init; } = [];
    public IReadOnlyList<TrasladoActivos> SolicitudesRelevantes { get; init; } = [];
    public IReadOnlyList<string> Discrepancias { get; init; } = [];
    public IReadOnlyList<string> Observaciones { get; init; } = [];
    public bool ConsultaFallidaSinEvidencia { get; init; }
}

internal static class CesesEvaluador
{
    public const int DiasMargenAntesIngreso = 4;
    public const int DiasMargenDespuesCese = 120;

    public static EvaluacionActivos EvaluarActivos(
        CesadoProceso cesado,
        IReadOnlyList<ZohoKardex> kardexes,
        IReadOnlyList<TrasladoActivos> solicitudes,
        bool kardexError,
        string? kardexErrorMensaje,
        bool solicitudError,
        string? solicitudErrorMensaje,
        string currentState,
        bool currentVerified)
    {
        var observaciones = new List<string>();
        var discrepancias = new List<string>();
        var consultaFallida = kardexError || solicitudError;
        if (kardexError) discrepancias.Add($"No se pudo consultar el Kardex: {kardexErrorMensaje}");
        if (solicitudError) discrepancias.Add($"No se pudieron consultar las solicitudes: {solicitudErrorMensaje}");

        var allDetails = kardexes.SelectMany(kardex => kardex.Detalles).ToList();
        var relevantDetails = allDetails.Where(detail => EsRelevante(cesado, detail)).ToList();
        var historicalDetails = allDetails.Where(detail => !EsRelevante(cesado, detail)).ToList();
        var relevantSolicitudes = solicitudes
            .Where(item => SolicitudEstadoCatalogo.EsRelevante(item.EstadoGeneral)
                           && EsRelevanteSolicitud(cesado, item))
            .ToList();
        var historicalSolicitudes = solicitudes
            .Where(item => !relevantSolicitudes.Contains(item))
            .ToList();

        if (consultaFallida)
        {
            observaciones.Add("No se pudo completar la consulta a Zoho; se conserva la verificación anterior.");
            return new EvaluacionActivos
            {
                Estado = currentState,
                TieneActivoVerificado = currentVerified,
                TieneActivoEmpresa = cesado.TieneActivoEmpresa,
                Discrepancias = discrepancias,
                Observaciones = observaciones,
                ConsultaFallidaSinEvidencia = true
            };
        }

        var assigned = relevantDetails.Count(detail => EsAsignado(detail.EstatusActivo));
        var desassigned = relevantDetails.Count(detail => Es(detail.EstatusActivo, ZohoKardexEstado.Desasignado));
        var temporary = relevantDetails.Count(detail => Es(detail.EstatusActivo, ZohoKardexEstado.DesasignadoTemporal));
        var unknown = relevantDetails.Count(detail => Es(detail.EstatusActivo, ZohoKardexEstado.Desconocido));
        var openSolicitudes = relevantSolicitudes
            .Count(item => !SolicitudEstadoCatalogo.EsFinal(item.EstadoGeneral));
        var hasHistoricalRecords = historicalDetails.Count > 0 || historicalSolicitudes.Count > 0;

        string state;
        if (assigned > 0)
        {
            state = openSolicitudes > 0
                ? CesadoProcesoEstado.EnDevolucion
                : CesadoProcesoEstado.ConActivos;
            observaciones.Add("Tiene equipos pendientes de devolución.");
        }
        else if (temporary > 0 || unknown > 0)
        {
            state = CesadoProcesoEstado.Discrepancia;
            discrepancias.Add("Hay equipos con estado temporal o desconocido que requieren revisión.");
        }
        else if (openSolicitudes > 0)
        {
            state = CesadoProcesoEstado.EnDevolucion;
            observaciones.Add("Hay una gestión de devolución en curso.");
        }
        else if (desassigned > 0)
        {
            state = CesadoProcesoEstado.SinActivosConfirmados;
            observaciones.Add("Los equipos vinculados figuran devueltos.");
        }
        else
        {
            state = CesadoProcesoEstado.SinActivosConfirmados;
            observaciones.Add(hasHistoricalRecords
                ? "No se encontraron activos pendientes correspondientes a esta relación laboral. Existen registros de periodos anteriores que puedes consultar con Administración si fuera necesario."
                : "Zoho no registra activos ni solicitudes para esta relación laboral.");
        }

        if (assigned == 0 && relevantSolicitudes.Count == 0)
        {
            observaciones.Add("No requiere devolución de equipos.");
        }

        return new EvaluacionActivos
        {
            Estado = state,
            TieneActivoVerificado = relevantDetails.Count > 0,
            TieneActivoEmpresa = cesado.TieneActivoEmpresa,
            ActivosTotal = relevantDetails.Count,
            ActivosPendientes = assigned,
            ActivosDesasignados = desassigned,
            KardexTotal = kardexes.Count,
            SolicitudesTotal = relevantSolicitudes.Count,
            DetallesRelevantes = relevantDetails,
            SolicitudesRelevantes = relevantSolicitudes,
            Discrepancias = discrepancias,
            Observaciones = observaciones
        };
    }

    public static LiberacionEvaluacionDto EvaluarLiberacion(CesadoProceso cesado)
    {
        var pendientes = new List<string>();
        var observaciones = new List<string>();
        var activosPendientes = cesado.Activos.Count(item => EsAsignado(item.EstadoActivo));
        var activosTemporales = cesado.Activos.Count(item => Es(item.EstadoActivo, ZohoKardexEstado.DesasignadoTemporal));
        var activosDesconocidos = cesado.Activos.Count(item => Es(item.EstadoActivo, ZohoKardexEstado.Desconocido));
        var discrepancias = cesado.Activos.Count(item =>
            string.Equals(item.EstadoVerificacion, CesadoProcesoEstado.Discrepancia, StringComparison.OrdinalIgnoreCase));

        var relevantes = cesado.Traslados
            .Where(item => SolicitudEstadoCatalogo.EsRelevante(item.EstadoGeneral))
            .ToList();
        var resueltas = relevantes.Count(item => SolicitudEstadoCatalogo.EsFinal(item.EstadoGeneral));
        var abiertas = relevantes
            .Where(item => !SolicitudEstadoCatalogo.EsFinal(item.EstadoGeneral))
            .ToList();
        foreach (var solicitud in abiertas)
        {
            pendientes.Add($"{solicitud.NroSolicitud ?? solicitud.ZohoRecordId}: {solicitud.EstadoGeneral}");
        }

        if (activosPendientes > 0)
        {
            pendientes.Add($"{activosPendientes} activo(s) con estado ASIGNADO/ASIGNADO TEMPORAL.");
        }

        if (activosTemporales > 0 || activosDesconocidos > 0)
        {
            pendientes.Add("Hay activos temporales o con estado desconocido; requieren revisión empresarial.");
        }

        if (discrepancias > 0)
        {
            pendientes.Add($"{discrepancias} activo(s) en discrepancia.");
        }

        var estadoVerificacion = cesado.EstadoVerificacionActivos;
        var sinActivosVerificados = string.Equals(estadoVerificacion, CesadoProcesoEstado.SinActivosConfirmados, StringComparison.OrdinalIgnoreCase)
                                    && cesado.Activos.Count == 0
                                    && abiertas.Count == 0
                                    && activosPendientes == 0
                                    && activosTemporales == 0
                                    && activosDesconocidos == 0;
        if (sinActivosVerificados)
        {
            observaciones.Add("No requiere liberación por activos.");
            return new LiberacionEvaluacionDto
            {
                CesadoProcesoID = cesado.CesadoProcesoID,
                NoRequiereLiberacionPorActivos = true,
                PuedeProponerLiberacion = false,
                RequiereRevision = false,
                EstadoPropuesto = CesadoProcesoEstado.SinActivosConfirmados,
                EstadoVerificacionActivos = estadoVerificacion,
                ActivosPendientes = 0,
                SolicitudesRelevantes = relevantes.Count,
                SolicitudesResueltas = resueltas,
                Pendientes = pendientes,
                Observaciones = observaciones
            };
        }

        var requiereRevision = false;
        var puedeProponer = false;
        var estadoPropuesto = estadoVerificacion;

        switch (estadoVerificacion)
        {
            case CesadoProcesoEstado.Liberado:
                puedeProponer = true;
                estadoPropuesto = CesadoProcesoEstado.Liberado;
                observaciones.Add("El expediente ya figura como liberado.");
                break;
            case CesadoProcesoEstado.ConActivos:
                estadoPropuesto = CesadoProcesoEstado.ConActivos;
                observaciones.Add("Existen activos pendientes de devolución.");
                break;
            case CesadoProcesoEstado.EnDevolucion:
                estadoPropuesto = CesadoProcesoEstado.EnDevolucion;
                observaciones.Add("Hay una devolución en curso; espera su cierre.");
                break;
            case CesadoProcesoEstado.Discrepancia:
                requiereRevision = true;
                estadoPropuesto = CesadoProcesoEstado.Discrepancia;
                observaciones.Add("Hay discrepancias que requieren revisión manual.");
                break;
            case CesadoProcesoEstado.SinEvidencia:
                requiereRevision = true;
                estadoPropuesto = CesadoProcesoEstado.SinEvidencia;
                observaciones.Add("No hay evidencia suficiente de ausencia de activos.");
                break;
            case CesadoProcesoEstado.SinActivosConfirmados:
                puedeProponer = activosPendientes == 0 && abiertas.Count == 0 && activosTemporales == 0 && activosDesconocidos == 0;
                estadoPropuesto = puedeProponer ? CesadoProcesoEstado.SinActivosConfirmados : CesadoProcesoEstado.EnDevolucion;
                if (!puedeProponer) observaciones.Add("Los activos están desasignados, pero aún hay solicitudes relevantes abiertas.");
                break;
            default:
                requiereRevision = true;
                observaciones.Add("El expediente aún no tiene verificación de activos.");
                break;
        }

        if (puedeProponer && (activosPendientes > 0 || activosTemporales > 0 || activosDesconocidos > 0 || discrepancias > 0))
        {
            puedeProponer = false;
        }

        var huerfanas = cesado.Traslados.Count(item => SolicitudEstadoCatalogo.EsHuerfana(item.EstadoGeneral));
        if (huerfanas > 0)
        {
            observaciones.Add($"{huerfanas} solicitud(es) SIN CONTABILIZAR se consideran provisionalmente no relevantes.");
        }

        return new LiberacionEvaluacionDto
        {
            CesadoProcesoID = cesado.CesadoProcesoID,
            NoRequiereLiberacionPorActivos = false,
            PuedeProponerLiberacion = puedeProponer,
            RequiereRevision = requiereRevision,
            EstadoPropuesto = estadoPropuesto,
            EstadoVerificacionActivos = estadoVerificacion,
            ActivosPendientes = activosPendientes,
            SolicitudesRelevantes = relevantes.Count,
            SolicitudesResueltas = resueltas,
            Pendientes = pendientes,
            Observaciones = observaciones
        };
    }

    public static bool EsRelevante(CesadoProceso cesado, ZohoKardexDetalle detail)
    {
        if (cesado.FechaIngreso is null || cesado.FechaCese is null) return true;
        var from = cesado.FechaIngreso.Value.AddDays(-DiasMargenAntesIngreso);
        var to = cesado.FechaCese.Value.AddDays(DiasMargenDespuesCese);
        var assigned = detail.FechaAsignacion ?? from;
        var released = detail.FechaDesasignacion ?? to;
        return assigned <= to && released >= from;
    }

    public static bool EsRelevanteSolicitud(CesadoProceso cesado, TrasladoActivos solicitud)
    {
        if (solicitud.CesadoID == cesado.CesadoProcesoID) return true;
        if (cesado.FechaIngreso is null || cesado.FechaCese is null) return true;
        var stamp = solicitud.FechaHoraSolicitud ?? solicitud.FechaHoraAtencion;
        if (stamp is null) return true;
        var fecha = PeruTime.PeruDate(stamp.Value);
        var from = cesado.FechaIngreso.Value.AddDays(-DiasMargenAntesIngreso);
        var to = cesado.FechaCese.Value.AddDays(DiasMargenDespuesCese);
        return fecha >= from && fecha <= to;
    }

    public static string EstadoVerificacionActivo(string estado, string overallState)
    {
        if (Es(estado, ZohoKardexEstado.Desasignado)) return CesadoProcesoEstado.SinActivosConfirmados;
        if (EsAsignado(estado)) return CesadoProcesoEstado.ConActivos;
        if (Es(estado, ZohoKardexEstado.DesasignadoTemporal) || Es(estado, ZohoKardexEstado.Desconocido))
        {
            return CesadoProcesoEstado.Discrepancia;
        }

        return overallState;
    }

    public static bool EsAsignado(string? estado) =>
        Es(estado, ZohoKardexEstado.Asignado) || Es(estado, ZohoKardexEstado.AsignadoTemporal);

    public static bool Es(string? estado, string expected) =>
        string.Equals(estado?.Trim(), expected, StringComparison.OrdinalIgnoreCase);

    public static string NormalizeDocument(string? value) =>
        new string((value ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());
}
