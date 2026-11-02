using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ibr.Application.Integrations;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Buk;

/// <summary>
/// Cliente de la API de Buk. No conoce URLs ni tokens: recibe el <c>ConnectionID</c> de la
/// conexión que se está ejecutando y la fábrica le entrega un <see cref="HttpClient"/> ya
/// apuntado y autenticado con los datos de <b>esa</b> fila.
/// </summary>
internal interface IBukApiClient
{
    Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken);

    Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken);

    Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken);

    Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken);

    Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken);

    Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(int connectionId, CancellationToken cancellationToken);
}

internal sealed class BukApiClient(IIntegrationClientFactory clients, IOptions<BukOptions> options) : IBukApiClient
{
    private const int MinPageSize = 25;
    private const int MaxPageSize = 100;
    private const int MaxPages = 1000;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken) =>
        GetAllAsync<BukArea>(connectionId, "organization/areas?status=both", cancellationToken);

    public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken) =>
        GetAllAsync<BukCargo>(connectionId, "roles", cancellationToken);

    public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken) =>
        GetAllAsync<BukEmployee>(connectionId, "employees/active", cancellationToken);

    public async Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken)
    {
        using var client = await clients.CreateAsync(connectionId, cancellationToken);
        var maxRetries = Math.Max(0, options.Value.EmployeeDetailMaxRetries);

        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"employees/{employeeId}");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (response.IsSuccessStatusCode)
            {
                var payload = await response.Content.ReadFromJsonAsync<BukEmployeeResponse>(JsonOptions, cancellationToken);
                return payload?.Data;
            }

            var retryable = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
            if (!retryable || attempt >= maxRetries)
            {
                throw new InvalidOperationException($"Buk respondió HTTP {(int)response.StatusCode} para el empleado {employeeId}.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt)), cancellationToken);
        }
    }

    public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
        GetAllAsync<BukEarnedVacation>(connectionId, $"employees/{employeeId}/earned_vacations", cancellationToken);

    public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(int connectionId, CancellationToken cancellationToken) =>
        GetAllAsync<BukVacationRequest>(connectionId, "vacations/requested", cancellationToken);

    private async Task<IReadOnlyList<T>> GetAllAsync<T>(int connectionId, string path, CancellationToken cancellationToken)
    {
        using var client = await clients.CreateAsync(connectionId, cancellationToken);
        var pageSize = Math.Clamp(options.Value.PageSize, MinPageSize, MaxPageSize);
        var items = new List<T>();

        for (var page = 1; page <= MaxPages; page++)
        {
            if (page > 1 && options.Value.RequestDelayMilliseconds > 0)
            {
                await Task.Delay(options.Value.RequestDelayMilliseconds, cancellationToken);
            }

            var separator = path.Contains('?') ? '&' : '?';
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{path}{separator}page={page}&page_size={pageSize}");

            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }
            catch (HttpRequestException exception)
            {
                throw new InvalidOperationException(
                    "No se pudo conectar con la API de Buk. Revisa la URL base de la conexión y la red.", exception);
            }

            using (response)
            {
                await EnsureSuccessAsync(response, path, cancellationToken);

                var payload = await response.Content.ReadFromJsonAsync<BukPage<T>>(JsonOptions, cancellationToken)
                    ?? throw new InvalidOperationException("Buk devolvió una respuesta vacía o inválida.");

                items.AddRange(payload.Data ?? []);
                var totalPages = payload.Pagination?.TotalPages ?? 1;
                if (page >= totalPages) break;
            }
        }

        return items;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string path, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;

        var code = (int)response.StatusCode;
        var message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                "Buk rechazó las credenciales. Revisa que la clave de configuración de la conexión tenga un token válido con permisos de lectura.",
            HttpStatusCode.NotFound =>
                $"Buk no encontró el endpoint '{path}'. Revisa que la URL base de la conexión incluya el país correcto (ej. /api/v1/peru).",
            HttpStatusCode.TooManyRequests =>
                "Buk limitó las solicitudes (HTTP 429). Espera unos minutos y vuelve a intentar.",
            _ =>
                $"Buk respondió HTTP {code} al consultar '{path}'."
        };

        await response.Content.ReadAsByteArrayAsync(cancellationToken);
        throw new InvalidOperationException(message);
    }
}
