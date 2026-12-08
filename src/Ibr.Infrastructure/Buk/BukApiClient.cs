using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ibr.Application.Integrations;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Buk;

/// <summary>
/// Cliente de la API de Buk. No conoce URLs ni tokens: recibe el <c>ConnectionID</c> de la
/// conexión que se está ejecutando y la fábrica le entrega un <see cref="HttpClient"/> ya
/// apuntado y autenticado con los datos de <b>esa</b> fila. El cliente se reutiliza entre
/// llamadas de la misma conexión: criar uno por request volvía a leer <c>IntegrationConnections</c>
/// a cada rato. El throttle ya no son sleeps fijos: lo aplica el token bucket del pipeline.
/// </summary>
internal enum BukEmployeeLookupStatus
{
    Found,
    NotFound,
    Error
}

/// <summary>
/// Resultado de una consulta individual a <c>employees/{id}</c>. Distingue el 404 (el vínculo no
/// existe en Buk) de un error técnico: el primero es una señal de conciliación, el segundo nunca
/// debe inactivar a un colaborador.
/// </summary>
internal sealed record BukEmployeeLookup(
    BukEmployeeLookupStatus Status,
    BukEmployee? Employee = null,
    string? Error = null);

internal interface IBukApiClient
{
    Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken);

    Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken);

    Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken);

    /// <summary>Historial de Buk: todos los vínculos, incluidos los cesados (ruta configurable).</summary>
    Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(int connectionId, string path, CancellationToken cancellationToken);

    /// <summary>Busca por número de documento (GET employees?document_number=...).</summary>
    Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(int connectionId, string documentNumber, CancellationToken cancellationToken);

    Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken);

    /// <summary>
    /// Consulta individual discriminando el 404 de un error técnico. Es la base de la detección de
    /// bajas: solo un detalle encontrado con estado inactivo confirma la situación; un 404 se
    /// concilia por documento y un error técnico no cambia el estado local.
    /// </summary>
    Task<BukEmployeeLookup> LookupEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken);

    Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken);

    Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(
        int connectionId,
        BukVacationRequestFilter? filter,
        CancellationToken cancellationToken);

    /// <summary>
    /// Consulta puntual de una solicitud. Devuelve <c>null</c> cuando Buk responde 404: es la
    /// comprobación fuerte de ausencia antes de marcar una solicitud para auditoría.
    /// </summary>
    Task<BukVacationRequest?> GetRequestedVacationAsync(int connectionId, int vacationId, CancellationToken cancellationToken);

    Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int connectionId, CancellationToken cancellationToken);

    Task<BukVacationsAvailable?> GetAvailableVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken);

    Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(int connectionId, CancellationToken cancellationToken);
}

internal sealed class BukApiClient(IIntegrationClientFactory clients, IOptions<BukOptions> options) : IBukApiClient
{
    private const int MinPageSize = 25;
    private const int MaxPageSize = 100;
    private const int MaxPages = 1000;

    /// <summary>Páginas simultáneas al descargar un listado: la columna vertebral la frena el token bucket.</summary>
    private const int PageConcurrency = 4;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // El HttpClient de IHttpClientFactory no owns el handler: cachearlo por conexión es seguro y
    // evita releer la fila de IntegrationConnections (y refrescar el token) en cada petición.
    private readonly ConcurrentDictionary<int, Task<HttpClient>> clientsPerConnection = new();

    public Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken) =>
        GetAllAsync<BukArea>(connectionId, "organization/areas?status=both", cancellationToken);

    public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken) =>
        GetAllAsync<BukCargo>(connectionId, "roles", cancellationToken);

    public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken) =>
        GetAllAsync<BukEmployee>(connectionId, "employees/active", cancellationToken);

    public Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(int connectionId, string path, CancellationToken cancellationToken) =>
        GetAllAsync<BukEmployee>(connectionId, path, cancellationToken);

    public async Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken)
    {
        var lookup = await LookupEmployeeAsync(connectionId, employeeId, cancellationToken);
        if (lookup.Status == BukEmployeeLookupStatus.Error)
        {
            throw new InvalidOperationException(lookup.Error);
        }

        return lookup.Employee;
    }

    public async Task<BukEmployeeLookup> LookupEmployeeAsync(
        int connectionId,
        int employeeId,
        CancellationToken cancellationToken)
    {
        var client = await GetClientAsync(connectionId, cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"employees/{employeeId}");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound) return new BukEmployeeLookup(BukEmployeeLookupStatus.NotFound);

        // Un 401/403 es un problema de credenciales de toda la corrida: debe abortar, no contarse
        // como error de un colaborador. El resto de respuestas no exitosas sí es error técnico.
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            await EnsureSuccessAsync(response, $"employees/{employeeId}", cancellationToken);
        }

        if (!response.IsSuccessStatusCode)
        {
            return new BukEmployeeLookup(
                BukEmployeeLookupStatus.Error,
                Error: $"employees/{employeeId} respondió HTTP {(int)response.StatusCode}.");
        }

        var payload = await response.Content.ReadFromJsonAsync<BukEmployeeResponse>(JsonOptions, cancellationToken);
        return payload?.Data is { } detail
            ? new BukEmployeeLookup(BukEmployeeLookupStatus.Found, detail)
            : new BukEmployeeLookup(BukEmployeeLookupStatus.NotFound);
    }

    public async Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(
        int connectionId,
        string documentNumber,
        CancellationToken cancellationToken)
    {
        var client = await GetClientAsync(connectionId, cancellationToken);
        var path = $"employees?document_number={Uri.EscapeDataString(documentNumber)}";
        var page = await GetPageAsync<BukEmployee>(client, path, 1, MaxPageSize, cancellationToken);
        return page.Data ?? [];
    }

    public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
        GetAllAsync<BukEarnedVacation>(connectionId, $"employees/{employeeId}/earned_vacations", cancellationToken);

    public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(
        int connectionId,
        BukVacationRequestFilter? filter,
        CancellationToken cancellationToken)
    {
        var query = new List<string>();
        if (filter?.Date is { } date) query.Add($"date={Format(date)}");
        if (filter?.EndDate is { } endDate) query.Add($"end_date={Format(endDate)}");
        if (filter?.EndAfter is { } endAfter) query.Add($"end_after={Format(endAfter)}");
        if (filter?.StartBefore is { } startBefore) query.Add($"start_before={Format(startBefore)}");
        if (!string.IsNullOrWhiteSpace(filter?.Status)) query.Add($"status={Uri.EscapeDataString(filter.Status.Trim())}");

        var path = query.Count == 0
            ? "vacations/requested"
            : $"vacations/requested?{string.Join('&', query)}";

        return GetAllAsync<BukVacationRequest>(connectionId, path, cancellationToken);
    }

    public async Task<BukVacationRequest?> GetRequestedVacationAsync(
        int connectionId,
        int vacationId,
        CancellationToken cancellationToken)
    {
        var client = await GetClientAsync(connectionId, cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"vacations/{vacationId}");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureSuccessAsync(response, $"vacations/{vacationId}", cancellationToken);

        var payload = await response.Content.ReadFromJsonAsync<BukVacationRequestResponse>(JsonOptions, cancellationToken);
        return payload?.Data;
    }

    public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int connectionId, CancellationToken cancellationToken) =>
        GetAllAsync<BukCompany>(connectionId, "companies", cancellationToken);

    public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(int connectionId, CancellationToken cancellationToken) =>
        GetAllAsync<BukVacationDefinition>(connectionId, "vacation_definitions", cancellationToken);

    public async Task<BukVacationsAvailable?> GetAvailableVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken)
    {
        var client = await GetClientAsync(connectionId, cancellationToken);
        var path = $"employees/{employeeId}/vacations_available";
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureSuccessAsync(response, path, cancellationToken);

        // vacations_available responde PLANO (no envuelto en "data" como earned_vacations).
        // Se valida la forma antes de deserializar: un array vacío es un saldo cero legítimo,
        // pero una propiedad ausente/nula, una raíz inesperada o una bolsa mal formada no deben
        // convertirse en ceros silenciosos. Esas respuestas se rechazan y el llamador conserva
        // el saldo previo.
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(raw);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("vacations", out var vacations)
            || vacations.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException(
                $"vacations_available devolvió un contrato inesperado para EmployeeID {employeeId}.");
        }

        foreach (var item in vacations.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("name", out var name)
                || name.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(name.GetString())
                || !item.TryGetProperty("stock", out var stock)
                || stock.ValueKind != JsonValueKind.Number
                || !stock.TryGetDecimal(out _))
            {
                throw new InvalidOperationException(
                    $"vacations_available devolvió una bolsa inválida para EmployeeID {employeeId}.");
            }
        }

        return JsonSerializer.Deserialize<BukVacationsAvailable>(raw, JsonOptions);
    }

    private async Task<IReadOnlyList<T>> GetAllAsync<T>(int connectionId, string path, CancellationToken cancellationToken)
    {
        var client = await GetClientAsync(connectionId, cancellationToken);
        var pageSize = Math.Clamp(options.Value.PageSize, MinPageSize, MaxPageSize);

        var first = await GetPageAsync<T>(client, path, 1, pageSize, cancellationToken);
        if (first.Data is null)
            throw new InvalidOperationException($"Buk devolvió una página sin data para {path}; no se puede considerar un feed completo.");
        var items = new List<T>(first.Data);

        var declaredPages = first.Pagination?.TotalPages
            ?? throw new InvalidOperationException($"Buk devolvió paginación incompleta para {path}; el feed no se persistió.");
        if (declaredPages < 0 || declaredPages > MaxPages)
            throw new InvalidOperationException($"Buk reportó {declaredPages} páginas para {path}; el feed no se persistió porque excede el rango validado.");
        if (declaredPages == 0)
        {
            if (items.Count != 0)
                throw new InvalidOperationException($"Buk reportó cero páginas con datos no vacíos para {path}; el feed es inconsistente.");
            return items;
        }
        if (items.Count == 0 && declaredPages > 1)
            throw new InvalidOperationException($"Buk reportó {declaredPages} páginas sin filas en la primera página para {path}; el feed es incompleto.");
        var totalPages = declaredPages;
        if (totalPages <= 1) return items;

        // Conocido el total, el resto de páginas baja en paralelo y en orden por slot; el ritmo
        // lo pone el token bucket del pipeline, no un Sleep por página.
        var remaining = new BukPage<T>[totalPages - 1];
        await Parallel.ForEachAsync(
            Enumerable.Range(2, totalPages - 1),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Min(PageConcurrency, totalPages - 1),
                CancellationToken = cancellationToken,
            },
            async (page, token) => remaining[page - 2] = await GetPageAsync<T>(client, path, page, pageSize, token));

        foreach (var page in remaining)
        {
            if (page.Data is null)
                throw new InvalidOperationException($"Buk devolvió una página sin data para {path}; no se puede considerar un feed completo.");
            if (page.Pagination?.TotalPages is not { } pageTotal || pageTotal != totalPages)
                throw new InvalidOperationException($"Buk devolvió paginación incompleta o cambió el total de páginas durante la lectura de {path}; el feed no se considera completo.");
            if (page.Data.Count == 0)
                throw new InvalidOperationException($"Buk devolvió una página vacía dentro de {path}; el feed no se considera completo.");
            items.AddRange(page.Data);
        }

        return items;
    }

    private static async Task<BukPage<T>> GetPageAsync<T>(HttpClient client, string path, int page, int pageSize, CancellationToken cancellationToken)
    {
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
            return await response.Content.ReadFromJsonAsync<BukPage<T>>(JsonOptions, cancellationToken)
                ?? throw new InvalidOperationException("Buk devolvió una respuesta vacía o inválida.");
        }
    }

    private static string Format(DateOnly date) =>
        date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<HttpClient> GetClientAsync(int connectionId, CancellationToken cancellationToken)
    {
        var creation = clientsPerConnection.GetOrAdd(
            connectionId,
            (id, factory) => factory.CreateAsync(id, cancellationToken),
            clients);

        try
        {
            return await creation;
        }
        catch
        {
            // Una creación fallida no queda cacheada: la siguiente llamada reintenta (o falla fresh).
            clientsPerConnection.TryRemove(connectionId, out _);
            throw;
        }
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
