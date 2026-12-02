using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Ibr.Application.Ceses;
using Ibr.Application.Zoho;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Zoho;

/// <summary>
/// Cliente de solo lectura de Zoho CRM v8 para el Kardex (Sin_t_tulo3) y las solicitudes
/// (SOLICITUD_FINANZAS). Usa Search API por documento. No usa COQL ni escribe en Zoho.
/// </summary>
internal sealed class ZohoKardexReader(
    IHttpClientFactory httpClientFactory,
    IZohoAuthService auth,
    IOptions<ZohoOptions> options) : IZohoKardexReader
{
    private const string KardexModule = "Sin_t_tulo3";
    private const string SolicitudModule = "SOLICITUD_FINANZAS";
    private const int PerPage = 50;
    private const int MaxPages = 20;

    private static readonly string KardexFields = string.Join(",", new[]
    {
        "Name", "NOMBRE_COMPLETO", "ESTATUS_DE_TRABAJADOR", "ESTATUS_DE_ATENCION",
        "ESTATUS_DE_GENERAL_DE_TRABAJADOR", "VALIDACION_FINANZAS", "ASIGNADO_EN",
        "ASIGNADO_EN_SEDE", "ASIGNADO_EN_DOMICILIO", "SEDE", "LINEA", "DEPARTAMENTO",
        "DETALLE_DE_SOLICITUD", "ESTADO_DE_TI", "FECHA_DE_INGRESO", "FECHA_DE_CESE",
        "FECHA_DE_LIBERACI_N_DE_LIQUI", "FECHA_DE_RECEPCI_N_DE_DOCUMENTO",
        "FECHA_Y_HORA_DE_REGISTRO", "FECHA_Y_HORA_NUEVA_SOLICITUD",
        "CORRELATIVO_NUEVA_SOLICITUD", "SOLICITUD_A_FINANZAS", "VALOR_DE_ACTIVO_EN_SOLES",
        "Last_Activity_Time"
    });

    private static readonly string KardexDetailFields = string.Join(",", new[]
    {
        "Name", "NOMBRE_COMPLETO", "ESTATUS_DE_TRABAJADOR", "ESTATUS_DE_ATENCION",
        "ESTATUS_DE_GENERAL_DE_TRABAJADOR", "VALIDACION_FINANZAS", "ASIGNADO_EN",
        "ASIGNADO_EN_SEDE", "ASIGNADO_EN_DOMICILIO", "SEDE", "LINEA", "DEPARTAMENTO",
        "DETALLE_DE_SOLICITUD", "ESTADO_DE_TI", "FECHA_DE_INGRESO", "FECHA_DE_CESE",
        "FECHA_DE_LIBERACI_N_DE_LIQUI", "FECHA_DE_RECEPCI_N_DE_DOCUMENTO",
        "FECHA_Y_HORA_DE_REGISTRO", "FECHA_Y_HORA_NUEVA_SOLICITUD",
        "CORRELATIVO_NUEVA_SOLICITUD", "SOLICITUD_A_FINANZAS", "VALOR_DE_ACTIVO_EN_SOLES",
        "Last_Activity_Time", "DETALLE_DE_EQUIPOS"
    });

    private static readonly string SolicitudFields = string.Join(",", new[]
    {
        "Name", "TIPO_DE_DOCUMENTO", "NRO_SOLICITUD", "TIPO_DE_SOLICITUD",
        "DETALLE_DE_SOLICITUD", "SUBTIPO_DE_SOLICITUD", "TIPO_DE_SOLICITUD_EN_SEDE",
        "ESTADO_GENERAL", "ESTADO_DE_REVISION", "ESTADO_TI", "CONFIRMACION_DE_TI",
        "CASO_RESUELTO", "MOTIVO_DE_CAMBIO", "MOTIVO_DE_DESESTIMIENTO",
        "SEDE_DE_ASIGNACION", "PARA_SER_ASIGNADO_EN", "CONDICION_DE_ACTIVO",
        "EQUIPO_A_ENTREGAR_O_RECOGER", "ORIGEN_DE_TRASLADO", "DESTINO_DE_TRASLADO",
        "BIEN_A_TRASLADAR", "CANTIDAD", "ID_KARDEX", "TICKET_DE_SOLICITUD",
        "TICKET_DE_CONTROL_DE_ACT", "FECHA_Y_HORA_DE_SOLICITUD",
        "FECHA_ESTIMADA_DE_ATENCION", "FECHA_Y_HORA_DE_ATENCION",
        "FECHA_Y_HORA_DE_DESESTIMIENTO", "FECHA_DE_RECHAZO",
        "FECHA_CARGOS_ATENDIDOS_ENTREGADOS_A_TI", "FECHA_CARGOS_ATENDIDOS_ENTREGADOS_FINANZAS",
        "FECHA_DE_LIBERACION_FINANZAS", "FECHA_DE_CESE", "FECHA_DE_INGRESO",
        "FECHA_REPORTE_DE_REMUNERACIONES", "FECHA_DE_ENVIO_DE_MACRO_REMUNERACIONES",
        "FECHA_DE_PAGO_DE_LIQUIDACION", "FECHA_VERIFICACION_INVENTARIO",
        "FECHA_INICIAL_DE_VERIFICACION_KARDEX", "VERIFICACION_INICIAL_DE_KARDEX_DE_TRASLADO",
        "VERIFICACION_DEL_INVENTARIO", "COORDINACION_CON_COLABORADOR_EL_TRASLADO",
        "Last_Activity_Time", "Email", "NOMBRE", "CAMPA_A", "UNIDAD_DE_NEGOCIO",
        "NUMERO_DE_CONTACTO1", "NUMERO_DE_CONTACTO_EMERGENCIA"
    });

    public async Task<IReadOnlyList<ZohoKardexDto>> SearchKardexAsync(
        string documentNumber,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeDocument(documentNumber);
        if (string.IsNullOrWhiteSpace(normalized)) return [];

        var ids = await SearchIdsAsync(KardexModule, normalized, cancellationToken);
        var records = new List<ZohoKardexDto>(ids.Count);
        foreach (var id in ids)
        {
            var record = await GetKardexAsync(id, cancellationToken);
            if (record is null) continue;
            if (!string.Equals(NormalizeDocument(record.DocumentNumber), normalized, StringComparison.OrdinalIgnoreCase)) continue;
            records.Add(record);
        }

        return records;
    }

    public async Task<ZohoKardexDto?> GetKardexAsync(
        string zohoRecordId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(zohoRecordId)) return null;
        var url = $"{options.Value.CrmBaseUrl}/{KardexModule}/{Uri.EscapeDataString(zohoRecordId)}" +
                  $"?fields={Uri.EscapeDataString(KardexDetailFields)}";
        using var document = await GetJsonAsync(url, cancellationToken);
        if (document is null) return null;
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
        var record = data.EnumerateArray().FirstOrDefault();
        return record.ValueKind == JsonValueKind.Object ? MapKardex(record) : null;
    }

    public async Task<IReadOnlyList<TrasladoZohoDto>> SearchSolicitudesAsync(
        string documentNumber,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeDocument(documentNumber);
        if (string.IsNullOrWhiteSpace(normalized)) return [];

        var results = new List<TrasladoZohoDto>();
        string? pageToken = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var url = $"{options.Value.CrmBaseUrl}/{SolicitudModule}/search?criteria=" +
                      $"{Uri.EscapeDataString($"(Name:equals:{normalized})")}" +
                      $"&fields={Uri.EscapeDataString(SolicitudFields)}&per_page={PerPage}";
            if (!string.IsNullOrWhiteSpace(pageToken))
            {
                url += $"&page_token={Uri.EscapeDataString(pageToken)}";
            }

            using var document = await GetJsonAsync(url, cancellationToken);
            if (document is null) break;
            if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) break;

            foreach (var record in data.EnumerateArray())
            {
                if (record.ValueKind != JsonValueKind.Object) continue;
                var mapped = MapSolicitud(record);
                if (!string.Equals(NormalizeDocument(mapped.DocumentNumber), normalized, StringComparison.OrdinalIgnoreCase)) continue;
                results.Add(mapped);
            }

            pageToken = ReadNextPageToken(document.RootElement);
            if (string.IsNullOrWhiteSpace(pageToken)) break;
        }

        return results;
    }

    private async Task<List<string>> SearchIdsAsync(string module, string normalizedDocument, CancellationToken cancellationToken)
    {
        var ids = new List<string>();
        string? pageToken = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var url = $"{options.Value.CrmBaseUrl}/{module}/search?criteria=" +
                      $"{Uri.EscapeDataString($"(Name:equals:{normalizedDocument})")}" +
                      $"&fields=Name&per_page={PerPage}";
            if (!string.IsNullOrWhiteSpace(pageToken))
            {
                url += $"&page_token={Uri.EscapeDataString(pageToken)}";
            }

            using var document = await GetJsonAsync(url, cancellationToken);
            if (document is null) break;
            if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) break;

            foreach (var record in data.EnumerateArray())
            {
                var name = ReadString(record, "Name");
                var id = ReadString(record, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;
                if (!string.Equals(NormalizeDocument(name), normalizedDocument, StringComparison.OrdinalIgnoreCase)) continue;
                ids.Add(id);
            }

            pageToken = ReadNextPageToken(document.RootElement);
            if (string.IsNullOrWhiteSpace(pageToken)) break;
        }

        return ids.Distinct(StringComparer.Ordinal).ToList();
    }

    private static ZohoKardexDto MapKardex(JsonElement record)
    {
        var details = new List<ZohoKardexDetalleDto>();
        if (record.TryGetProperty("DETALLE_DE_EQUIPOS", out var detailArray) && detailArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in detailArray.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var detailId = ReadString(item, "id");
                if (string.IsNullOrWhiteSpace(detailId)) continue;
                details.Add(new ZohoKardexDetalleDto
                {
                    ZohoDetalleRecordId = detailId,
                    TipoActivo = ReadString(item, "ACTIVO_TECNOLOGICO") ?? string.Empty,
                    IdentificadorActivo = ReadString(item, "IDENTIFICADOR_O_SERIE_DE_ACT"),
                    NumeroSerie = ReadString(item, "LinkingModule30_Serial_Number"),
                    EstatusActivo = ReadString(item, "ESTATUS_DE_ACTIVO_TECNOLOGICO") ?? string.Empty,
                    FechaAsignacion = ReadDateOnly(item, "FECHA_DE_ASIGNACION"),
                    FechaDesasignacion = ReadDateOnly(item, "FECHA_DESASIGNACION"),
                    AsignacionEn = ReadString(item, "ASIGNACION_EN"),
                    Observaciones = ReadString(item, "OBSERVACIONES"),
                    CreatedTime = ReadDateTime(item, "Created_Time"),
                    ModifiedTime = ReadDateTime(item, "Modified_Time")
                });
            }
        }

        return new ZohoKardexDto
        {
            ZohoRecordId = ReadString(record, "id") ?? string.Empty,
            DocumentNumber = ReadString(record, "Name") ?? string.Empty,
            NombreCompleto = ReadString(record, "NOMBRE_COMPLETO"),
            EstatusTrabajador = ReadString(record, "ESTATUS_DE_TRABAJADOR"),
            EstatusAtencion = ReadString(record, "ESTATUS_DE_ATENCION"),
            EstatusGeneralTrabajador = ReadString(record, "ESTATUS_DE_GENERAL_DE_TRABAJADOR"),
            ValidacionFinanzas = ReadString(record, "VALIDACION_FINANZAS"),
            AsignadoEn = ReadString(record, "ASIGNADO_EN"),
            AsignadoEnSede = ReadBool(record, "ASIGNADO_EN_SEDE"),
            AsignadoEnDomicilio = ReadBool(record, "ASIGNADO_EN_DOMICILIO"),
            Sede = ReadString(record, "SEDE"),
            Linea = ReadString(record, "LINEA"),
            Departamento = ReadString(record, "DEPARTAMENTO"),
            DetalleSolicitud = ReadString(record, "DETALLE_DE_SOLICITUD"),
            EstadoTI = ReadString(record, "ESTADO_DE_TI"),
            FechaIngreso = ReadDateOnly(record, "FECHA_DE_INGRESO"),
            FechaCese = ReadDateOnly(record, "FECHA_DE_CESE"),
            FechaLiberacionLiquidacion = ReadDateOnly(record, "FECHA_DE_LIBERACI_N_DE_LIQUI"),
            FechaRecepcionDocumento = ReadDateTime(record, "FECHA_DE_RECEPCI_N_DE_DOCUMENTO"),
            FechaRegistro = ReadDateTime(record, "FECHA_Y_HORA_DE_REGISTRO"),
            FechaNuevaSolicitud = ReadDateTime(record, "FECHA_Y_HORA_NUEVA_SOLICITUD"),
            Correlativo = ReadString(record, "CORRELATIVO_NUEVA_SOLICITUD"),
            SolicitudReferencia = ReadString(record, "SOLICITUD_A_FINANZAS"),
            ValorActivoSoles = ReadDecimal(record, "VALOR_DE_ACTIVO_EN_SOLES"),
            ZohoLastActivityTime = ReadDateTime(record, "Last_Activity_Time"),
            Detalles = details
        };
    }

    private static TrasladoZohoDto MapSolicitud(JsonElement record) => new()
    {
        ZohoRecordId = ReadString(record, "id") ?? string.Empty,
        DocumentNumber = ReadString(record, "Name") ?? string.Empty,
        DocumentType = ReadString(record, "TIPO_DE_DOCUMENTO"),
        NroSolicitud = ReadString(record, "NRO_SOLICITUD"),
        TipoSolicitud = ReadString(record, "TIPO_DE_SOLICITUD"),
        DetalleSolicitud = ReadString(record, "DETALLE_DE_SOLICITUD"),
        SubtipoSolicitud = ReadString(record, "SUBTIPO_DE_SOLICITUD"),
        TipoSolicitudSede = ReadString(record, "TIPO_DE_SOLICITUD_EN_SEDE"),
        EstadoGeneral = ReadString(record, "ESTADO_GENERAL"),
        EstadoRevision = ReadString(record, "ESTADO_DE_REVISION"),
        EstadoTI = ReadString(record, "ESTADO_TI"),
        ConfirmacionTI = ReadString(record, "CONFIRMACION_DE_TI"),
        CasoResuelto = ReadString(record, "CASO_RESUELTO"),
        MotivoCambio = ReadString(record, "MOTIVO_DE_CAMBIO"),
        MotivoDesestimiento = ReadString(record, "MOTIVO_DE_DESESTIMIENTO"),
        SedeAsignacion = ReadString(record, "SEDE_DE_ASIGNACION"),
        ParaSerAsignadoEn = ReadString(record, "PARA_SER_ASIGNADO_EN"),
        CondicionActivo = ReadString(record, "CONDICION_DE_ACTIVO"),
        EquipoAEntregarORecoger = ReadString(record, "EQUIPO_A_ENTREGAR_O_RECOGER"),
        OrigenTraslado = ReadString(record, "ORIGEN_DE_TRASLADO"),
        DestinoTraslado = ReadString(record, "DESTINO_DE_TRASLADO"),
        BienATrasladar = ReadString(record, "BIEN_A_TRASLADAR"),
        Cantidad = ReadInt(record, "CANTIDAD"),
        ZohoKardexRecordId = ReadLookupId(record, "ID_KARDEX"),
        ZohoNumeroSolicitudRecordId = ReadLookupId(record, "TICKET_DE_SOLICITUD"),
        ZohoControlActivoRecordId = ReadLookupId(record, "TICKET_DE_CONTROL_DE_ACT"),
        FechaHoraSolicitud = ReadDateTime(record, "FECHA_Y_HORA_DE_SOLICITUD"),
        FechaEstimadaAtencion = ReadDateOnly(record, "FECHA_ESTIMADA_DE_ATENCION"),
        FechaHoraAtencion = ReadDateTime(record, "FECHA_Y_HORA_DE_ATENCION"),
        FechaHoraDesestimiento = ReadDateTime(record, "FECHA_Y_HORA_DE_DESESTIMIENTO"),
        FechaRechazo = ReadDateTime(record, "FECHA_DE_RECHAZO"),
        FechaCargosATI = ReadDateTime(record, "FECHA_CARGOS_ATENDIDOS_ENTREGADOS_A_TI"),
        FechaCargosAFinanzas = ReadDateTime(record, "FECHA_CARGOS_ATENDIDOS_ENTREGADOS_FINANZAS"),
        FechaLiberacionFinanzas = ReadDateOnly(record, "FECHA_DE_LIBERACION_FINANZAS"),
        FechaCese = ReadDateOnly(record, "FECHA_DE_CESE"),
        FechaIngreso = ReadDateOnly(record, "FECHA_DE_INGRESO"),
        FechaReporteRemuneraciones = ReadDateOnly(record, "FECHA_REPORTE_DE_REMUNERACIONES"),
        FechaEnvioMacroRemuneraciones = ReadDateOnly(record, "FECHA_DE_ENVIO_DE_MACRO_REMUNERACIONES"),
        FechaPagoLiquidacion = ReadDateOnly(record, "FECHA_DE_PAGO_DE_LIQUIDACION"),
        FechaVerificacionInventario = ReadDateTime(record, "FECHA_VERIFICACION_INVENTARIO"),
        FechaInicialVerificacionKardex = ReadDateTime(record, "FECHA_INICIAL_DE_VERIFICACION_KARDEX"),
        VerificacionInicialKardex = ReadBool(record, "VERIFICACION_INICIAL_DE_KARDEX_DE_TRASLADO"),
        VerificacionInventario = ReadBool(record, "VERIFICACION_DEL_INVENTARIO"),
        CoordinacionColaborador = ReadBool(record, "COORDINACION_CON_COLABORADOR_EL_TRASLADO"),
        ZohoLastActivityTime = ReadDateTime(record, "Last_Activity_Time"),
        SolicitanteCorreo = ReadString(record, "Email"),
        NombreCompleto = ReadString(record, "NOMBRE"),
        Campania = ReadString(record, "CAMPA_A"),
        UnidadNegocio = ReadString(record, "UNIDAD_DE_NEGOCIO"),
        Telefono = ReadString(record, "NUMERO_DE_CONTACTO1"),
        ContactoEmergencia = ReadString(record, "NUMERO_DE_CONTACTO_EMERGENCIA"),
        Distrito = ReadString(record, "DISTRITO2"),
        Direccion = ReadString(record, "DIRECCION"),
        Referencias = ReadString(record, "REFERENCIAS"),
        Ticket = ReadString(record, "TICKET"),
        Correlativo = ReadString(record, "CORRELATIVO")
    };

    private async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        var token = await auth.GetAccessTokenAsync(cancellationToken);
        using var client = httpClientFactory.CreateClient(ZohoOptions.HttpClientName);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", token);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.NoContent) return null;
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            {
                if (attempt == 3)
                {
                    throw new HttpRequestException(
                        $"Zoho no respondió correctamente tras {attempt} intentos (HTTP {(int)response.StatusCode}).");
                }

                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(attempt * 2);
                await Task.Delay(delay, cancellationToken);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"Zoho devolvió HTTP {(int)response.StatusCode} ({response.StatusCode}).");
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(content)) return null;
            try
            {
                return JsonDocument.Parse(content);
            }
            catch (JsonException exception)
            {
                throw new InvalidOperationException("Zoho devolvió una respuesta JSON inválida.", exception);
            }
        }

        return null;
    }

    private static string? ReadNextPageToken(JsonElement root)
    {
        if (!root.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object) return null;
        if (info.TryGetProperty("more_records", out var more) && more.ValueKind != JsonValueKind.True) return null;
        return info.TryGetProperty("next_page_token", out var token) && token.ValueKind == JsonValueKind.String
            ? token.GetString()
            : null;
    }

    private static string NormalizeDocument(string? value) =>
        new string((value ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());

    private static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? ReadLookupId(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        if (value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty("id", out var id)
            && id.ValueKind == JsonValueKind.String)
        {
            return id.GetString();
        }

        return null;
    }

    private static bool? ReadBool(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed,
            _ => null
        };
    }

    private static int? ReadInt(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out number) ? number : null;
    }

    private static decimal? ReadDecimal(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)) return number;
        return value.ValueKind == JsonValueKind.String
               && decimal.TryParse(value.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out number)
            ? number
            : null;
    }

    private static DateTime? ReadDateTime(JsonElement element, string property)
    {
        var text = ReadString(element, property);
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value)
            ? value.UtcDateTime
            : null;
    }

    private static DateOnly? ReadDateOnly(JsonElement element, string property)
    {
        var text = ReadString(element, property);
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value)
            ? DateOnly.FromDateTime(value.DateTime)
            : null;
    }
}
