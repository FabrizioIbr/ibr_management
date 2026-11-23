using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ibr.Api.Controllers;
using Ibr.Application.Remuneraciones;
using Microsoft.AspNetCore.Components;

namespace Ibr.Web.Services;

/// <summary>
/// Cliente HTTP del asistente de importación de Remuneraciones. Consume los endpoints
/// <c>/api/remuneraciones/importacion/*</c> y traduce los ProblemDetails a mensajes de UI.
/// </summary>
public sealed class RemuneracionesImportacionApiClient(HttpClient http, NavigationManager navigation)
{
    private const string BasePath = "api/remuneraciones/importacion";

    public async Task<ImportacionPreviewDto> PrevisualizarAsync(
        Stream archivo,
        string nombreArchivo,
        DateOnly? fechaCorte = null,
        CancellationToken cancellationToken = default)
    {
        using var content = new MultipartFormDataContent();
        var streamContent = new StreamContent(archivo);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue(
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(streamContent, "archivo", nombreArchivo);
        if (fechaCorte is { } corte)
        {
            content.Add(new StringContent(corte.ToString("yyyy-MM-dd")), "fechaCorte");
        }

        using var response = await http.PostAsync(Url("preview"), content, cancellationToken);
        return await ReadAsync<ImportacionPreviewDto>(response, cancellationToken);
    }

    public async Task<ImportacionMapeoDto> MapearAsync(int loteId, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            Url("mapear"), new { loteId }, cancellationToken);
        return await ReadAsync<ImportacionMapeoDto>(response, cancellationToken);
    }

    public async Task<ImportacionAsignacionDto> AsignarAsync(
        int solicitudId,
        int loteId,
        string periodo,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsJsonAsync(
            Url($"solicitud/{solicitudId}/asignar"), new { loteId, periodo }, cancellationToken);
        return await ReadAsync<ImportacionAsignacionDto>(response, cancellationToken);
    }

    public async Task<IReadOnlyList<ImportacionSolicitudDto>> GetSolicitudesAsync(
        int loteId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(Url($"lote/{loteId}/solicitudes"), cancellationToken);
        return await ReadAsync<List<ImportacionSolicitudDto>>(response, cancellationToken);
    }

    public async Task<ImportacionValidacionComprasDto> ValidarComprasAsync(
        int loteId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            Url("validar-compras"), new { loteId }, cancellationToken);
        return await ReadAsync<ImportacionValidacionComprasDto>(response, cancellationToken);
    }

    public async Task<IReadOnlyList<ImportacionStagingRowDto>> GetStagingAsync(
        int loteId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(Url($"lote/{loteId}/staging"), cancellationToken);
        return await ReadAsync<List<ImportacionStagingRowDto>>(response, cancellationToken);
    }

    public async Task<ImportacionAcumuladasDto> ProcesarAcumuladasAsync(
        int loteId,
        IReadOnlyList<int> filasStaging,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            Url("acumuladas"), new { loteId, filasStaging }, cancellationToken);
        return await ReadAsync<ImportacionAcumuladasDto>(response, cancellationToken);
    }

    public async Task<ImportacionPublicacionDto> PublicarAsync(
        int loteId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            Url("publicar"), new { loteId }, cancellationToken);
        return await ReadAsync<ImportacionPublicacionDto>(response, cancellationToken);
    }

    private string Url(string relative) =>
        new Uri(new Uri(navigation.BaseUri), $"{BasePath}/{relative}").ToString();

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                ?? throw new InvalidOperationException("La API devolvió una respuesta vacía.");
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new InvalidOperationException(ExtractError(body, response.StatusCode));
    }

    private static string ExtractError(string body, System.Net.HttpStatusCode statusCode)
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                if (root.TryGetProperty("detail", out var detail) && !string.IsNullOrWhiteSpace(detail.GetString()))
                {
                    return detail.GetString()!;
                }

                if (root.TryGetProperty("title", out var title) && !string.IsNullOrWhiteSpace(title.GetString()))
                {
                    return title.GetString()!;
                }
            }
            catch (JsonException)
            {
                // Respuesta no JSON: se usa el texto tal cual.
            }

            return body.Length > 500 ? body[..500] : body;
        }

        return $"La API respondió {(int)statusCode} ({statusCode}).";
    }
}
