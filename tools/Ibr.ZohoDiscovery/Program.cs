using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ibr.Application.Zoho;
using Ibr.Infrastructure.Zoho;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

Console.OutputEncoding = Encoding.UTF8;

var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddUserSecrets(System.Reflection.Assembly.GetExecutingAssembly(), optional: true)
    .AddEnvironmentVariables()
    .Build();

var services = new ServiceCollection();
services.AddLogging(builder => builder
    .SetMinimumLevel(LogLevel.Warning)
    .AddSimpleConsole(options =>
    {
        options.SingleLine = true;
        options.TimestampFormat = "HH:mm:ss ";
    }));
services.AddZohoInfrastructure(configuration);

await using var provider = services.BuildServiceProvider();
var options = provider.GetRequiredService<IOptions<ZohoOptions>>().Value;
var auth = provider.GetRequiredService<IZohoAuthService>();
var httpFactory = provider.GetRequiredService<IHttpClientFactory>();
var settings = DiscoverySettings.Parse(args);

try
{
    await ZohoDiscovery.RunAsync(options, auth, httpFactory, settings, CancellationToken.None);
    return 0;
}
catch (ZohoConfigurationException exception)
{
    Console.WriteLine("ERROR: configuraciÃ³n de Zoho incompleta.");
    Console.WriteLine(exception.Message);
    return 1;
}
catch (ZohoAuthenticationException exception)
{
    Console.WriteLine("ERROR: no se pudo obtener el access token de Zoho.");
    Console.WriteLine(exception.Message);
    return 1;
}
catch (Exception exception)
{
    Console.WriteLine("ERROR inesperado durante el descubrimiento.");
    Console.WriteLine(exception.Message);
    return 1;
}

internal sealed record DiscoverySettings(
    bool ModulesOnly,
    bool FieldsOnly,
    string? Module,
    int MaxScan,
    int Samples,
    string? Document,
    bool Coql,
    IReadOnlyList<string> Modules)
{
    public static DiscoverySettings Parse(string[] args)
    {
        var modulesOnly = false;
        var fieldsOnly = false;
        var coql = false;
        string? module = null;
        string? document = null;
        var maxScan = 500;
        var samples = 5;
        var modules = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--modules-only":
                    modulesOnly = true;
                    break;
                case "--fields-only":
                    fieldsOnly = true;
                    break;
                case "--coql":
                    coql = true;
                    break;
                case "--module" when i + 1 < args.Length:
                    module = args[++i];
                    break;
                case "--modules" when i + 1 < args.Length:
                    modules.AddRange(args[++i]
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
                case "--document" when i + 1 < args.Length:
                    document = args[++i];
                    break;
                case "--max-scan" when i + 1 < args.Length && int.TryParse(args[i + 1], out var scan):
                    maxScan = scan;
                    i++;
                    break;
                case "--samples" when i + 1 < args.Length && int.TryParse(args[i + 1], out var sampleCount):
                    samples = sampleCount;
                    i++;
                    break;
            }
        }

        return new DiscoverySettings(
            modulesOnly,
            fieldsOnly,
            module,
            Math.Max(0, maxScan),
            Math.Clamp(samples, 0, 20),
            document,
            coql,
            modules);
    }
}

internal static class ZohoDiscovery
{
    private const int MaxScanRecords = 30000;
    private const int ScanPageSize = 200;
    private const int SampleFieldLimit = 50;

    public static async Task RunAsync(
        ZohoOptions options,
        IZohoAuthService auth,
        IHttpClientFactory httpFactory,
        DiscoverySettings settings,
        CancellationToken cancellationToken)
    {
        Console.WriteLine("Zoho Discovery â€” SOLO LECTURA");
        Console.WriteLine($"API: {options.ApiDomain} | versiÃ³n: {options.ApiVersion}");
        Console.WriteLine();

        var token = await auth.GetTokenAsync(cancellationToken);
        Console.WriteLine($"Token: OK | vence: {token.ExpiresAt:yyyy-MM-dd HH:mm:ss zzz}");
        Console.WriteLine($"Scopes concedidos: {(string.IsNullOrWhiteSpace(token.Scope) ? "no informados" : token.Scope)}");
        Console.WriteLine();

        using var http = httpFactory.CreateClient(ZohoOptions.HttpClientName);

        var modules = await ListModulesAsync(http, options, token.AccessToken, cancellationToken);
        PrintRelevantModules(modules);
        if (settings.ModulesOnly) return;

        if (settings.Modules.Count > 0)
        {
            foreach (var requested in settings.Modules)
            {
                Console.WriteLine($"===== MÃ“DULO: {requested} =====");
                var resolved = SelectModule(modules, requested) ?? requested;
                var moduleFields = await ListFieldsAsync(http, options, resolved, token.AccessToken, cancellationToken);

                if (!string.IsNullOrWhiteSpace(settings.Document))
                {
                    foreach (var document in settings.Document.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        await PrintDocumentQueryAsync(http, options, resolved, moduleFields, document, settings.Coql, token.AccessToken, cancellationToken);
                    }
                }
            }

            return;
        }

        var configured = settings.Module ?? options.ModuleApiName("TrasladoActivos");
        var module = SelectModule(modules, configured);
        if (string.IsNullOrWhiteSpace(module))
        {
            Console.WriteLine("No se pudo identificar el mÃ³dulo. Define Zoho:Modules:TrasladoActivos o usa --module <API_NAME>.");
            return;
        }

        Console.WriteLine($"MÃ³dulo seleccionado: {module}");
        Console.WriteLine();

        var fields = await ListFieldsAsync(http, options, module, token.AccessToken, cancellationToken);
        if (fields.Count == 0)
        {
            Console.WriteLine("No se pudieron leer los campos del mÃ³dulo.");
            return;
        }

        if (settings.FieldsOnly) return;

        var total = await GetTotalAsync(http, options, module, token.AccessToken, cancellationToken);
        Console.WriteLine($"Registros totales del mÃ³dulo: {(total.HasValue ? total.Value.ToString("N0") : "no disponible")}");
        Console.WriteLine();

        var systemFields = await ProbeSystemFieldsAsync(http, options, module, token.AccessToken, cancellationToken);
        if (settings.Samples > 0)
        {
            await PrintSamplesAsync(http, options, module, fields, systemFields, settings.Samples, token.AccessToken, cancellationToken);
        }

        if (settings.MaxScan > 0)
        {
            await PrintFieldValuesAsync(http, options, module, fields, total, settings.MaxScan, token.AccessToken, cancellationToken);
        }
        else
        {
            Console.WriteLine("== VALORES DISTINTOS: omitido (usa --max-scan N para un escaneo acotado) ==");
            Console.WriteLine();
        }

        await PrintDeletedApiAsync(http, options, module, token.AccessToken, cancellationToken);

        if (!string.IsNullOrWhiteSpace(settings.Document))
        {
            await PrintDocumentQueryAsync(http, options, module, fields, settings.Document.Trim(), settings.Coql, token.AccessToken, cancellationToken);
        }
    }

    private static void PrintRelevantModules(IReadOnlyList<ZohoModule> modules)
    {
        var keywords = new[]
        {
            "inventario", "inventory", "activo", "asset", "equipo", "equipment",
            "almacen", "warehouse", "asignacion", "assignment", "desasignacion",
            "colaborador", "empleado", "employee", "solicitud", "request",
            "traslado", "transfer", "producto", "product", "detalle", "detail",
            "administracion", "admin", "finanza", "ti", "soporte", "devolucion"
        };

        Console.WriteLine("== MÃ“DULOS POTENCIALMENTE RELEVANTES PARA ACTIVOS ==");
        var relevant = modules
            .Where(module =>
            {
                var text = Normalize($"{module.ApiName} {module.ModuleName} {module.PluralLabel} {module.SingularLabel}");
                return keywords.Any(keyword => text.Contains(keyword, StringComparison.Ordinal));
            })
            .OrderBy(module => module.ApiName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (relevant.Count == 0)
        {
            Console.WriteLine("  (ninguno coincide por nombre; revisar la lista completa de mÃ³dulos)");
        }
        else
        {
            foreach (var module in relevant)
            {
                Console.WriteLine($"  {module.ApiName} | {module.PluralLabel} | id={module.Id} | {(module.ApiSupported ? "API" : "sin API")}");
            }
        }

        Console.WriteLine();
    }

    private static async Task<List<ZohoModule>> ListModulesAsync(
        HttpClient http,
        ZohoOptions options,
        string token,
        CancellationToken cancellationToken)
    {
        Console.WriteLine("== MÃ“DULOS (settings/modules) ==");
        var result = await TryGetJsonAsync(
            http, $"{options.CrmBaseUrl}/settings/modules", token, cancellationToken);

        if (result.Document is null)
        {
            Console.WriteLine($"No se pudo listar mÃ³dulos: {result.Error}");
            Console.WriteLine();
            return [];
        }

        using (result.Document)
        {
            if (!result.Document.RootElement.TryGetProperty("modules", out var modulesElement)
                || modulesElement.ValueKind != JsonValueKind.Array)
            {
                Console.WriteLine("La respuesta de mÃ³dulos no trajo el arreglo 'modules'.");
                Console.WriteLine();
                return [];
            }

            var modules = new List<ZohoModule>();
            foreach (var element in modulesElement.EnumerateArray())
            {
                modules.Add(new ZohoModule(
                    ReadInt(element, "id") ?? 0,
                    Text(element, "api_name") ?? string.Empty,
                    Text(element, "module_name") ?? string.Empty,
                    Text(element, "plural_label") ?? string.Empty,
                    Text(element, "singular_label") ?? string.Empty,
                    Bool(element, "api_supported"),
                    Text(element, "generated_type")));
            }

            foreach (var module in modules.OrderBy(item => item.ApiName, StringComparer.OrdinalIgnoreCase))
            {
                var support = module.ApiSupported ? "API" : "sin API";
                Console.WriteLine($"  {module.ApiName} | id={module.Id} | {module.ModuleName} | {module.PluralLabel} | {module.SingularLabel} | {support} | {module.GeneratedType ?? "-"}");
            }

            Console.WriteLine($"Total de mÃ³dulos: {modules.Count}");
            Console.WriteLine();
            return modules;
        }
    }

    private static string? SelectModule(IReadOnlyList<ZohoModule> modules, string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var exact = modules.FirstOrDefault(module =>
                string.Equals(module.ApiName, configured, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                Console.WriteLine($"MÃ³dulo configurado encontrado: {exact.ApiName} ({exact.ModuleName})");
                return exact.ApiName;
            }

            Console.WriteLine($"El mÃ³dulo configurado {configured} no apareciÃ³ en settings/modules; se intentarÃ¡ igual.");
            return configured;
        }

        var candidate = modules.FirstOrDefault(module =>
            Normalize($"{module.ApiName} {module.ModuleName} {module.PluralLabel} {module.SingularLabel}")
                .Contains("trasladodeactivos", StringComparison.Ordinal));

        if (candidate is not null)
        {
            Console.WriteLine($"MÃ³dulo identificado por nombre: {candidate.ApiName} ({candidate.ModuleName})");
            return candidate.ApiName;
        }

        return null;
    }

    private static async Task<List<FieldInfo>> ListFieldsAsync(
        HttpClient http,
        ZohoOptions options,
        string module,
        string token,
        CancellationToken cancellationToken)
    {
        Console.WriteLine("== CAMPOS (settings/fields) ==");
        var url = $"{options.CrmBaseUrl}/settings/fields?module={Uri.EscapeDataString(module)}";
        var result = await TryGetJsonAsync(http, url, token, cancellationToken);
        if (result.Document is null)
        {
            Console.WriteLine($"No se pudieron leer los campos: {result.Error}");
            Console.WriteLine();
            return [];
        }

        using var document = result.Document;
        if (!document.RootElement.TryGetProperty("fields", out var fieldsElement)
            || fieldsElement.ValueKind != JsonValueKind.Array)
        {
            Console.WriteLine("La respuesta de campos no trajo el arreglo 'fields'.");
            Console.WriteLine();
            return [];
        }

        var fields = new List<FieldInfo>();
        foreach (var element in fieldsElement.EnumerateArray())
        {
            var apiName = Text(element, "api_name") ?? string.Empty;
            var label = Text(element, "field_label") ?? Text(element, "label") ?? apiName;
            var dataType = Text(element, "data_type") ?? string.Empty;
            var jsonType = Text(element, "json_type") ?? string.Empty;
            var picklist = ReadPicklist(element);

            fields.Add(new FieldInfo(
                Label: label,
                ApiName: apiName,
                DataType: dataType,
                JsonType: jsonType,
                PicklistValues: picklist,
                IsStatus: IsStatusField(apiName, label),
                IsTipoDocumento: IsTipoDocumentoField(apiName, label),
                LookupModule: ReadLookupModule(element),
                IsReadOnly: Bool(element, "read_only"),
                SubformFieldCount: ReadSubformFieldCount(element)));
        }

        foreach (var field in fields)
        {
            var extra = string.Empty;
            if (field.PicklistValues.Count > 0) extra += $" | picklist={field.PicklistValues.Count}";
            if (!string.IsNullOrWhiteSpace(field.LookupModule)) extra += $" | lookup={field.LookupModule}";
            if (field.SubformFieldCount > 0) extra += $" | subformFields={field.SubformFieldCount}";
            if (field.IsReadOnly) extra += " | readonly";
            Console.WriteLine($"  {field.Label} | {field.ApiName} | {field.DataType}/{field.JsonType}{extra}");
        }

        Console.WriteLine($"Total de campos: {fields.Count}");
        Console.WriteLine();

        PrintDateFields(fields);
        PrintStateRelatedFields(fields);
        PrintStatusAndDocumentFields(fields);
        PrintAllPicklists(fields);

        return fields;
    }

    private static void PrintAllPicklists(IReadOnlyList<FieldInfo> fields)
    {
        Console.WriteLine("== VALORES DE TODOS LOS PICKLIST (metadata) ==");
        var withValues = fields
            .Where(field => field.PicklistValues.Count > 0)
            .OrderBy(field => field.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (withValues.Count == 0)
        {
            Console.WriteLine("  (ninguno)");
            Console.WriteLine();
            return;
        }

        foreach (var field in withValues)
        {
            Console.WriteLine($"  {field.Label} | {field.ApiName}:");
            Console.WriteLine($"    {string.Join(" | ", field.PicklistValues)}");
        }

        Console.WriteLine();
    }

    private static void PrintDateFields(IReadOnlyList<FieldInfo> fields)
    {
        Console.WriteLine("== CAMPOS DE FECHA/HORA ==");
        var dates = fields
            .Where(field => IsDateType(field))
            .OrderBy(field => field.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (dates.Count == 0)
        {
            Console.WriteLine("  (ninguno)");
        }
        else
        {
            foreach (var field in dates)
            {
                Console.WriteLine($"  {field.Label} | {field.ApiName} | {field.DataType}/{field.JsonType}");
            }
        }

        var modifiedTime = fields.FirstOrDefault(field =>
            string.Equals(field.ApiName, "Modified_Time", StringComparison.OrdinalIgnoreCase));
        Console.WriteLine(modifiedTime is null
            ? "Modified_Time: NO presente en metadata."
            : "Modified_Time: presente en metadata.");
        Console.WriteLine();
    }

    private static void PrintStateRelatedFields(IReadOnlyList<FieldInfo> fields)
    {
        Console.WriteLine("== CAMPOS RELACIONADOS A ESTADOS/PROCESO ==");
        var matches = fields
            .Where(field => ContainsStateWord($"{field.Label} {field.ApiName}"))
            .OrderBy(field => field.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (matches.Count == 0)
        {
            Console.WriteLine("  (ninguno)");
        }
        else
        {
            foreach (var field in matches)
            {
                Console.WriteLine($"  {field.Label} | {field.ApiName} | {field.DataType}/{field.JsonType}");
            }
        }

        Console.WriteLine();
    }

    private static void PrintStatusAndDocumentFields(IReadOnlyList<FieldInfo> fields)
    {
        Console.WriteLine("== ESTADO Y TIPO DE DOCUMENTO (metadata) ==");

        var statusFields = fields.Where(field => field.IsStatus).ToList();
        if (statusFields.Count == 0)
        {
            Console.WriteLine("  Campo de estado: no identificado por etiqueta/api_name.");
        }
        else
        {
            foreach (var field in statusFields)
            {
                Console.WriteLine($"  Estado: {field.Label} ({field.ApiName}) | {field.DataType}/{field.JsonType}");
                PrintPicklist(field.PicklistValues);
            }
        }

        var documentFields = fields.Where(field => field.IsTipoDocumento).ToList();
        if (documentFields.Count == 0)
        {
            Console.WriteLine("  TipoDocumento: no identificado por etiqueta/api_name.");
        }
        else
        {
            foreach (var field in documentFields)
            {
                Console.WriteLine($"  Documento: {field.Label} ({field.ApiName}) | {field.DataType}/{field.JsonType}");
                PrintPicklist(field.PicklistValues);
            }
        }

        Console.WriteLine();
    }

    private static void PrintPicklist(IReadOnlyList<string> values)
    {
        if (values.Count == 0)
        {
            Console.WriteLine("    picklist: sin valores en metadata (se calcularÃ¡n desde registros)");
            return;
        }

        Console.WriteLine($"    picklist: {string.Join(", ", values)}");
    }

    private static async Task<int?> GetTotalAsync(
        HttpClient http,
        ZohoOptions options,
        string module,
        string token,
        CancellationToken cancellationToken)
    {
        var url = $"{options.CrmBaseUrl}/{Uri.EscapeDataString(module)}/actions/count";
        var result = await TryGetJsonAsync(http, url, token, cancellationToken);
        if (result.Document is null)
        {
            Console.WriteLine($"Conteo: no disponible ({result.Error})");
            return null;
        }

        using var document = result.Document;
        return ReadInt(document.RootElement, "count");
    }

    private static async Task<List<string>> ProbeSystemFieldsAsync(
        HttpClient http,
        ZohoOptions options,
        string module,
        string token,
        CancellationToken cancellationToken)
    {
        Console.WriteLine("== CAMPOS DE SISTEMA ==");
        var candidates = new[] { "id", "Created_Time", "Modified_Time", "Last_Activity_Time" };
        var found = new List<string>();

        foreach (var candidate in candidates)
        {
            var url = $"{options.CrmBaseUrl}/{Uri.EscapeDataString(module)}" +
                      $"?fields={Uri.EscapeDataString(candidate)}&per_page=1";
            var result = await TryGetJsonAsync(http, url, token, cancellationToken);
            if (result.Document is null)
            {
                Console.WriteLine($"  {candidate}: NO ({result.Error})");
                continue;
            }

            using var document = result.Document;
            var hasData = document.RootElement.TryGetProperty("data", out var data)
                          && data.ValueKind == JsonValueKind.Array;
            var first = hasData ? data.EnumerateArray().FirstOrDefault() : default;
            var present = hasData
                          && data.GetArrayLength() > 0
                          && first.ValueKind == JsonValueKind.Object
                          && first.TryGetProperty(candidate, out _);

            if (present) found.Add(candidate);
            Console.WriteLine($"  {candidate}: {(present ? "presente" : "no aparece en la muestra")}");
        }

        Console.WriteLine();
        return found;
    }

    private static async Task PrintSamplesAsync(
        HttpClient http,
        ZohoOptions options,
        string module,
        IReadOnlyList<FieldInfo> fields,
        IReadOnlyList<string> systemFields,
        int samples,
        string token,
        CancellationToken cancellationToken)
    {
        Console.WriteLine($"== {samples} REGISTROS DE EJEMPLO (estructura y valores personales enmascarados) ==");
        var sampleFields = BuildSampleFields(fields, systemFields);
        var fieldQuery = Uri.EscapeDataString(string.Join(",", sampleFields));
        var baseUrl = $"{options.CrmBaseUrl}/{Uri.EscapeDataString(module)}?fields={fieldQuery}&per_page={samples}";
        Console.WriteLine($"Campos solicitados en la muestra: {sampleFields.Count} (mÃ¡ximo 50 por API)");

        var useSort = systemFields.Contains("Modified_Time", StringComparer.OrdinalIgnoreCase);
        var url = useSort ? $"{baseUrl}&sort_by=Modified_Time&sort_order=desc" : baseUrl;
        var result = await TryGetJsonAsync(http, url, token, cancellationToken);
        if (result.Document is null)
        {
            var fallback = await TryGetJsonAsync(http, baseUrl, token, cancellationToken);
            if (fallback.Document is null)
            {
                Console.WriteLine($"No se pudieron leer registros: {fallback.Error}");
                Console.WriteLine();
                return;
            }

            result = fallback;
        }

        using var document = result.Document;
        if (!document.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array)
        {
            Console.WriteLine("La respuesta de registros no trajo el arreglo 'data'.");
            Console.WriteLine();
            return;
        }

        var records = data.EnumerateArray().ToList();
        Console.WriteLine($"Registros recibidos: {records.Count}");
        if (records.Count == 0)
        {
            Console.WriteLine();
            return;
        }

        var metadata = fields
            .GroupBy(field => field.ApiName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var union = new Dictionary<string, SampleField>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in records)
        {
            if (record.ValueKind != JsonValueKind.Object) continue;

            foreach (var property in record.EnumerateObject())
            {
                var field = metadata.GetValueOrDefault(property.Name);
                var maskValue = ShouldMaskValue(property.Name, field);
                var type = field is null
                    ? property.Value.ValueKind.ToString()
                    : $"{field.DataType}/{field.JsonType}";

                if (!union.TryGetValue(property.Name, out var sample))
                {
                    union[property.Name] = new SampleField(
                        property.Name,
                        field?.Label ?? property.Name,
                        type,
                        Render(property.Value, maskValue));
                }
                else if (sample.Value == "null" && property.Value.ValueKind != JsonValueKind.Null)
                {
                    union[property.Name] = sample with { Value = Render(property.Value, maskValue) };
                }
            }
        }

        foreach (var sample in union.Values.OrderBy(item => item.ApiName, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine($"  {sample.ApiName} | {sample.Type} | {sample.Value}");
        }

        Console.WriteLine();
        Console.WriteLine("Resumen de los 5 registros (solo campos seguros):");
        foreach (var (record, index) in records.Select((record, index) => (record, index)))
        {
            var id = Text(record, "id") ?? "sin id";
            var estado = records.Count > 0 ? ReadFirst(record, fields.Where(field => field.IsStatus)) : null;
            var tipoDocumento = ReadFirst(record, fields.Where(field => field.IsTipoDocumento));
            var modified = Text(record, "Modified_Time") ?? Text(record, "Modified_Time_ISO") ?? "sin Modified_Time";
            Console.WriteLine(
                $"  #{index + 1} id={id} | estado={estado ?? "-"} | tipoDocumento={tipoDocumento ?? "-"} | Modified_Time={modified}");
        }

        Console.WriteLine();
    }

    private static List<string> BuildSampleFields(
        IReadOnlyList<FieldInfo> fields,
        IReadOnlyList<string> systemFields)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? apiName)
        {
            if (string.IsNullOrWhiteSpace(apiName)) return;
            if (seen.Add(apiName) && result.Count < SampleFieldLimit) result.Add(apiName);
        }

        foreach (var field in systemFields) Add(field);

        var useful = fields
            .Where(field => field.IsStatus || field.IsTipoDocumento || IsDateType(field)
                            || IsPersonalField(field.ApiName, field.Label))
            .OrderByDescending(field => field.IsStatus)
            .ThenByDescending(field => field.IsTipoDocumento)
            .ThenBy(field => field.Label, StringComparer.OrdinalIgnoreCase);

        foreach (var field in useful) Add(field.ApiName);

        var excludedTypes = new[] { "fileupload", "image", "profileimage", "subform" };
        foreach (var field in fields.OrderBy(field => field.Label, StringComparer.OrdinalIgnoreCase))
        {
            if (excludedTypes.Any(type => field.DataType.Contains(type, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            Add(field.ApiName);
        }

        return result;
    }

    private static async Task PrintFieldValuesAsync(
        HttpClient http,
        ZohoOptions options,
        string module,
        IReadOnlyList<FieldInfo> fields,
        int? total,
        int maxScan,
        string token,
        CancellationToken cancellationToken)
    {
        var scanFields = fields
            .Where(field => field.IsStatus || field.IsTipoDocumento)
            .GroupBy(field => field.ApiName, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();

        if (scanFields.Count == 0) return;

        Console.WriteLine("== VALORES DISTINTOS EN REGISTROS (estado y TipoDocumento) ==");
        var limit = total.HasValue ? Math.Min(total.Value, Math.Min(maxScan, MaxScanRecords)) : Math.Min(maxScan, MaxScanRecords);
        var fieldList = string.Join(",", scanFields.Select(field => field.ApiName));
        var baseUrl = $"{options.CrmBaseUrl}/{Uri.EscapeDataString(module)}" +
                      $"?fields={Uri.EscapeDataString(fieldList)}&per_page={ScanPageSize}";
        var values = scanFields.ToDictionary(
            field => field.ApiName,
            _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);

        var scanned = 0;
        var page = 1;
        string? pageToken = null;
        while (scanned < limit)
        {
            var url = string.IsNullOrWhiteSpace(pageToken)
                ? $"{baseUrl}&page={page}"
                : $"{baseUrl}&page_token={Uri.EscapeDataString(pageToken)}";

            var result = await TryGetJsonAsync(http, url, token, cancellationToken);
            if (result.Document is null)
            {
                Console.WriteLine($"  Escaneo interrumpido en la página {page}: {result.Error}");
                break;
            }

            using var document = result.Document;
            if (!document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            var pageCount = 0;
            foreach (var record in data.EnumerateArray())
            {
                pageCount++;
                scanned++;
                foreach (var field in scanFields)
                {
                    var value = ReadFirst(record, [field]);
                    if (!string.IsNullOrWhiteSpace(value)) values[field.ApiName].Add(value);
                }
            }

            if (pageCount == 0) break;

            var more = false;
            string? nextToken = null;
            if (document.RootElement.TryGetProperty("info", out var info)
                && info.ValueKind == JsonValueKind.Object)
            {
                if (info.TryGetProperty("more_records", out var moreRecords))
                {
                    more = moreRecords.ValueKind == JsonValueKind.True;
                }

                nextToken = Text(info, "next_page_token");
            }

            if (!more) break;
            if (scanned >= limit) break;

            // Hasta 2,000 registros se pagina con 'page'. Después Zoho exige page_token.
            if (string.IsNullOrWhiteSpace(pageToken) && page < 10)
            {
                page++;
                continue;
            }

            pageToken = nextToken;
            if (string.IsNullOrWhiteSpace(pageToken))
            {
                Console.WriteLine("  Zoho indicó más registros pero no entregó next_page_token; se detiene aquí.");
                break;
            }

            if (scanned % 2000 == 0)
            {
                Console.WriteLine($"  ... escaneados {scanned:N0} registros");
            }
        }

        foreach (var field in scanFields)
        {
            var found = values[field.ApiName].OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToList();
            Console.WriteLine($"  {field.Label} ({field.ApiName}):");
            Console.WriteLine(found.Count == 0
                ? "    (sin valores)"
                : $"    {string.Join(" | ", found)}");
        }

        if (total.HasValue && scanned < total.Value)
        {
            Console.WriteLine($"  Escaneados {scanned:N0} de {total.Value:N0} registros (tope de la herramienta: {MaxScanRecords:N0}).");
        }
        else
        {
            Console.WriteLine($"  Escaneados {scanned:N0} registros.");
        }

        Console.WriteLine();
    }
    private static async Task PrintDeletedApiAsync(
        HttpClient http,
        ZohoOptions options,
        string module,
        string token,
        CancellationToken cancellationToken)
    {
        Console.WriteLine("== API DE REGISTROS ELIMINADOS ==");
        var url = $"{options.CrmBaseUrl}/{Uri.EscapeDataString(module)}/deleted?type=all&per_page=1";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await http.SendAsync(request, cancellationToken);
        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var code = ReadErrorCode(content);
            Console.WriteLine(
                $"No disponible con el scope actual: HTTP {(int)response.StatusCode}" +
                (string.IsNullOrWhiteSpace(code) ? "." : $" ({code})."));
            Console.WriteLine();
            return;
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            Console.WriteLine("Disponible. Zoho respondió sin contenido (0 registros eliminados en la ventana).");
            Console.WriteLine();
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(content);
            var count = document.RootElement.TryGetProperty("data", out var data)
                        && data.ValueKind == JsonValueKind.Array
                ? data.GetArrayLength()
                : 0;
            Console.WriteLine($"Disponible. Registros devueltos en la primera página: {count} (no se imprimen datos).");
        }
        catch (JsonException)
        {
            Console.WriteLine("Disponible, pero la respuesta no fue JSON válido.");
        }

        Console.WriteLine();
    }
    private static string? ReadFirst(JsonElement record, IEnumerable<FieldInfo> fields)
    {
        foreach (var field in fields)
        {
            if (!record.TryGetProperty(field.ApiName, out var value)) continue;

            var text = ValueText(value);
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }

        return null;
    }

    private static string? ValueText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    private static string Render(JsonElement value, bool personal)
    {
        if (personal) return "***";

        return value.ValueKind switch
        {
            JsonValueKind.String => Truncate(value.GetString() ?? string.Empty),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => "null",
            JsonValueKind.Object => "{...}",
            JsonValueKind.Array => $"[{value.GetArrayLength()} item(s)]",
            _ => value.ValueKind.ToString()
        };
    }

    private static string Truncate(string value) =>
        value.Length <= 80 ? value.ReplaceLineEndings(" ") : value[..80].ReplaceLineEndings(" ") + "â€¦";

    private static List<string> ReadPicklist(JsonElement field)
    {
        foreach (var name in new[] { "pick_list_values", "picklist_values", "values" })
        {
            if (!field.TryGetProperty(name, out var values) || values.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var result = new List<string>();
            foreach (var value in values.EnumerateArray())
            {
                var text = Text(value, "actual_value") ?? Text(value, "display_value") ?? Text(value, "value");
                if (!string.IsNullOrWhiteSpace(text)) result.Add(text);
            }

            if (result.Count > 0) return result;
        }

        return [];
    }

    private static string? ReadLookupModule(JsonElement field)
    {
        if (field.TryGetProperty("lookup", out var lookup)
            && lookup.ValueKind == JsonValueKind.Object
            && lookup.TryGetProperty("module", out var module)
            && module.ValueKind == JsonValueKind.String)
        {
            return module.GetString();
        }

        return null;
    }

    private static int ReadSubformFieldCount(JsonElement field)
    {
        if (field.TryGetProperty("subform", out var subform)
            && subform.ValueKind == JsonValueKind.Array)
        {
            return subform.GetArrayLength();
        }

        return 0;
    }

    private static bool IsStatusField(string apiName, string label)
    {
        var text = Normalize($"{apiName} {label}");
        return text.Contains("estado", StringComparison.Ordinal)
               || text.Contains("status", StringComparison.Ordinal);
    }

    private static bool IsTipoDocumentoField(string apiName, string label)
    {
        var text = Normalize($"{apiName} {label}");
        return text.Contains("tipodocumento", StringComparison.Ordinal)
               || text.Contains("tipodedocumento", StringComparison.Ordinal);
    }

    private static bool IsDateType(FieldInfo field)
    {
        var text = Normalize($"{field.DataType} {field.JsonType}");
        return text.Contains("date", StringComparison.Ordinal)
               || text.Contains("fecha", StringComparison.Ordinal);
    }

    private static bool ContainsStateWord(string value)
    {
        var text = Normalize(value);
        return new[]
        {
            "solicitud", "cargo", "atendido", "entregado", "revisado", "revision",
            "finanzas", "registrado", "estado", "status"
        }.Any(word => text.Contains(word, StringComparison.Ordinal));
    }

    private static bool ShouldMaskValue(string apiName, FieldInfo? field)
    {
        if (field is null) return true;
        if (IsPersonalField(apiName, field.Label)) return true;

        if (field.ApiName.Equals("TIPO_DE_DOCUMENTO", StringComparison.OrdinalIgnoreCase)
            || field.ApiName.Equals("ESTADO_TI", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var type = field.DataType.Trim().ToLowerInvariant();
        return type is not ("picklist" or "date" or "datetime" or "integer" or "bigint"
            or "double" or "decimal" or "currency" or "boolean" or "autonumber");
    }

    private static bool IsPersonalField(string apiName, string? label)
    {
        var text = Normalize($"{apiName} {label}");
        if (text.Contains("tipodocumento", StringComparison.Ordinal)
            || text.Contains("tipodedocumento", StringComparison.Ordinal))
        {
            return false;
        }

        return new[]
        {
            "documento", "dni", "ruc", "pasaporte", "carnet",
            "nombre", "apellido", "solicitante", "contacto",
            "correo", "email", "mail", "telefono", "celular", "movil",
            "direccion", "distrito", "referencia", "domicilio",
            "cuenta", "banco", "remuneracion", "sueldo"
        }.Any(word => text.Contains(word, StringComparison.Ordinal));
    }

    private static string Normalize(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        return builder.ToString().Replace("_", string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty);
    }

    private static string? Text(JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(property, out var value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool Bool(JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(property, out var value)
               && value.ValueKind == JsonValueKind.True;
    }

    private static int? ReadInt(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out number) ? number : null;
    }

    private static async Task<(JsonDocument? Document, string? Error)> TryGetJsonAsync(
        HttpClient http,
        string url,
        string token,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await GetJsonAsync(http, url, token, cancellationToken), null);
        }
        catch (ZohoApiException exception)
        {
            return (null, exception.Message);
        }
    }

    private static async Task<JsonDocument> GetJsonAsync(
        HttpClient http,
        string url,
        string token,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await http.SendAsync(request, cancellationToken);
        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var code = ReadErrorCode(content);
            throw new ZohoApiException(
                response.StatusCode,
                code,
                $"Zoho respondiÃ³ HTTP {(int)response.StatusCode}" +
                (string.IsNullOrWhiteSpace(code) ? "." : $" ({code})."));
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            throw new ZohoApiException(response.StatusCode, null, "Zoho devolviÃ³ una respuesta vacÃ­a.");
        }

        try
        {
            return JsonDocument.Parse(content);
        }
        catch (JsonException)
        {
            throw new ZohoApiException(response.StatusCode, "INVALID_JSON", "Zoho devolviÃ³ JSON invÃ¡lido.");
        }
    }

    private static string? ReadErrorCode(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;

            foreach (var name in new[] { "code", "error", "error_code" })
            {
                if (document.RootElement.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString();
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static async Task PrintDocumentQueryAsync(
        HttpClient http,
        ZohoOptions options,
        string module,
        IReadOnlyList<FieldInfo> fields,
        string document,
        bool coql,
        string token,
        CancellationToken cancellationToken)
    {
        Console.WriteLine("== CONSULTA INDIVIDUAL POR DOCUMENTO (solo lectura) ==");
        Console.WriteLine($"Documento normalizado: {new string(document.Where(char.IsLetterOrDigit).ToArray())}");

        var candidates = fields
            .Where(field => IsDocumentNumberField(field.ApiName, field.Label))
            .GroupBy(field => field.ApiName, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();

        Console.WriteLine(candidates.Count == 0
            ? "  No se identificó campo de número de documento por nombre; revisar metadata."
            : $"  Campos candidatos de documento: {string.Join(", ", candidates.Select(field => field.ApiName))}");

        var useful = fields
            .Where(field => field.IsStatus || field.IsTipoDocumento || IsDateType(field)
                            || IsMovementField(field.ApiName, field.Label)
                            || IsAssetField(field.ApiName, field.Label))
            .Select(field => field.ApiName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var fieldList = string.Join(",", useful.Take(45));
        var fieldQuery = string.IsNullOrWhiteSpace(fieldList) ? string.Empty : $"&fields={Uri.EscapeDataString(fieldList)}";

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var criteria = Uri.EscapeDataString($"({candidate.ApiName}:equals:{document})");
            var url = $"{options.CrmBaseUrl}/{Uri.EscapeDataString(module)}/search?criteria={criteria}&per_page=10{fieldQuery}";
            var result = await TryGetJsonAsync(http, url, token, cancellationToken);
            if (result.Document is null)
            {
                Console.WriteLine($"  {candidate.ApiName}: sin resultado ({result.Error})");
                continue;
            }

            using var documentJson = result.Document;
            if (!documentJson.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array)
            {
                Console.WriteLine($"  {candidate.ApiName}: respuesta sin arreglo 'data'.");
                continue;
            }

            var records = data.EnumerateArray().ToList();
            Console.WriteLine($"  {candidate.ApiName}: {records.Count} registro(s) en la primera página.");
            if (documentJson.RootElement.TryGetProperty("info", out var info)
                && info.ValueKind == JsonValueKind.Object
                && info.TryGetProperty("count", out var infoCount))
            {
                Console.WriteLine($"    total reportado (info.count): {ValueText(infoCount) ?? "n/d"}");
            }

            foreach (var (record, index) in records.Select((record, index) => (record, index)))
            {
                Console.WriteLine($"    #{index + 1} {SummarizeRecord(record, fields)}");
            }

            if (records.Count > 0)
            {
                await PrintSubformDetailAsync(http, options, module, records[0], fields, token, cancellationToken);
            }
        }

        // Búsqueda por palabra: no requiere conocer el api_name del documento.
        var wordUrl = $"{options.CrmBaseUrl}/{Uri.EscapeDataString(module)}/search?word={Uri.EscapeDataString(document)}&per_page=10{fieldQuery}";
        var wordResult = await TryGetJsonAsync(http, wordUrl, token, cancellationToken);
        if (wordResult.Document is null)
        {
            Console.WriteLine($"  Búsqueda por 'word': sin resultado ({wordResult.Error})");
        }
        else
        {
            using var wordJson = wordResult.Document;
            var count = wordJson.RootElement.TryGetProperty("data", out var wordData)
                        && wordData.ValueKind == JsonValueKind.Array
                ? wordData.GetArrayLength()
                : 0;
            Console.WriteLine($"  Búsqueda por 'word': {count} registro(s) en la primera página.");
        }

        if (coql)
        {
            await RunCoqlAsync(http, options, module, candidates, document, token, cancellationToken);
        }

        Console.WriteLine();
    }

    private static async Task RunCoqlAsync(
        HttpClient http,
        ZohoOptions options,
        string module,
        IReadOnlyList<FieldInfo> candidates,
        string document,
        string token,
        CancellationToken cancellationToken)
    {
        Console.WriteLine("== COQL (prueba de capacidad) ==");
        if (candidates.Count == 0)
        {
            Console.WriteLine("  Sin campo de documento identificado: no se ejecuta COQL.");
            return;
        }

        var field = candidates[0].ApiName;
        var query = $"select id, {field} from {module} where {field} = '{document.Replace("'", "''")}' limit 0, 20";
        var payload = JsonSerializer.Serialize(new { select_query = query });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{options.CrmBaseUrl}/coql")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await http.SendAsync(request, cancellationToken);
        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            Console.WriteLine($"  COQL no disponible: HTTP {(int)response.StatusCode} ({ReadErrorCode(content) ?? "sin código"}).");
            return;
        }

        try
        {
            using var json = JsonDocument.Parse(content);
            var count = json.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
                ? data.GetArrayLength()
                : 0;
            Console.WriteLine($"  COQL disponible: {count} registro(s) en la primera página.");
        }
        catch (JsonException)
        {
            Console.WriteLine("  COQL respondió algo que no es JSON válido.");
        }
    }

    private static string SummarizeRecord(JsonElement record, IReadOnlyList<FieldInfo> fields)
    {
        var parts = new List<string>();
        foreach (var field in fields.Where(field => field.IsStatus || field.IsTipoDocumento || IsDateType(field)
                                                      || IsMovementField(field.ApiName, field.Label)))
        {
            if (!record.TryGetProperty(field.ApiName, out var value)) continue;
            var text = ValueText(value);
            if (!string.IsNullOrWhiteSpace(text) && text.Length <= 80)
            {
                parts.Add($"{field.ApiName}={text}");
            }
        }

        foreach (var property in record.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Array)
            {
                parts.Add($"{property.Name}[{property.Value.GetArrayLength()}]");
            }
        }

        return parts.Count == 0 ? "(sin campos clave)" : string.Join(" | ", parts);
    }

    private static async Task PrintSubformDetailAsync(
        HttpClient http,
        ZohoOptions options,
        string module,
        JsonElement record,
        IReadOnlyList<FieldInfo> fields,
        string token,
        CancellationToken cancellationToken)
    {
        var idText = Text(record, "id") ?? (record.TryGetProperty("id", out var idValue) ? ValueText(idValue) : null);
        if (string.IsNullOrWhiteSpace(idText)) return;

        var detailFields = fields
            .Where(field => field.SubformFieldCount > 0 || field.IsAssetField())
            .Select(field => field.ApiName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (detailFields.Count == 0) return;

        var url = $"{options.CrmBaseUrl}/{Uri.EscapeDataString(module)}/{Uri.EscapeDataString(idText)}" +
                  $"?fields={Uri.EscapeDataString(string.Join(",", detailFields))}";
        var result = await TryGetJsonAsync(http, url, token, cancellationToken);
        if (result.Document is null)
        {
            Console.WriteLine($"    Detalle {idText}: no disponible ({result.Error})");
            return;
        }

        using var document = result.Document;
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            Console.WriteLine($"    Detalle {idText}: sin arreglo 'data'.");
            return;
        }

        var detail = data.EnumerateArray().FirstOrDefault();
        if (detail.ValueKind != JsonValueKind.Object)
        {
            Console.WriteLine($"    Detalle {idText}: registro vacío.");
            return;
        }

        Console.WriteLine($"    Detalle del registro {idText}:");
        foreach (var property in detail.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Array) continue;
            Console.WriteLine($"      {property.Name}: {property.Value.GetArrayLength()} item(s)");
            foreach (var item in property.Value.EnumerateArray().Take(20))
            {
                var parts = new List<string>();
                foreach (var child in item.EnumerateObject())
                {
                    if (child.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) continue;
                    var text = ValueText(child.Value);
                    if (!string.IsNullOrWhiteSpace(text) && text.Length <= 80)
                    {
                        parts.Add($"{child.Name}={text}");
                    }
                }

                if (parts.Count > 0) Console.WriteLine($"        - {string.Join(" | ", parts)}");
            }
        }
    }

    private static bool IsAssetField(this FieldInfo field) =>
        IsAssetField(field.ApiName, field.Label);

    private static bool IsDocumentNumberField(string apiName, string label)
    {
        var text = Normalize($"{apiName} {label}");
        if (text.Contains("tipodocumento", StringComparison.Ordinal)
            || text.Contains("tipodedocumento", StringComparison.Ordinal))
        {
            return false;
        }

        return text.Contains("documento", StringComparison.Ordinal)
               || text.Contains("dni", StringComparison.Ordinal)
               || text.Contains("ndoc", StringComparison.Ordinal)
               || text.Contains("nrodoc", StringComparison.Ordinal)
               || text.Contains("numerodoc", StringComparison.Ordinal);
    }

    private static bool IsMovementField(string apiName, string label)
    {
        var text = Normalize($"{apiName} {label}");
        return new[]
        {
            "solicitud", "traslado", "asignacion", "desasignacion", "devolucion",
            "cambio", "entrega", "retiro", "estado", "estatus", "tipo", "motivo", "observacion",
            "validacion", "liberacion", "asignado", "kardex", "cese", "ingreso", "pago", "liquidacion"
        }.Any(word => text.Contains(word, StringComparison.Ordinal));
    }

    private static bool IsAssetField(string apiName, string label)
    {
        var text = Normalize($"{apiName} {label}");
        return new[]
        {
            "activo", "equipo", "serial", "serie", "patrimonial", "codigo",
            "inventario", "producto", "modelo", "marca", "cantidad", "detalle"
        }.Any(word => text.Contains(word, StringComparison.Ordinal));
    }

    private sealed record ZohoModule(
        int Id,
        string ApiName,
        string ModuleName,
        string PluralLabel,
        string SingularLabel,
        bool ApiSupported,
        string? GeneratedType);

    private sealed record FieldInfo(
        string Label,
        string ApiName,
        string DataType,
        string JsonType,
        IReadOnlyList<string> PicklistValues,
        bool IsStatus,
        bool IsTipoDocumento,
        string? LookupModule,
        bool IsReadOnly,
        int SubformFieldCount);

    private sealed record SampleField(string ApiName, string Label, string Type, string Value);

    private sealed class ZohoApiException(HttpStatusCode statusCode, string? code, string message)
        : Exception(message)
    {
        public HttpStatusCode StatusCode { get; } = statusCode;
        public string? Code { get; } = code;
    }
}



