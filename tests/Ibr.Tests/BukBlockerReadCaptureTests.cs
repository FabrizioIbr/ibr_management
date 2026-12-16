using System.Security.Cryptography;
using System.Text.Json;
using Ibr.Application.Integrations;
using Ibr.Infrastructure;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ibr.Tests;

/// <summary>
/// Opt-in, read-only Buk capture for the blocker IDs. Runs only when explicitly enabled;
/// resolves the authenticated client from the isolated local clone and issues GET requests only.
/// </summary>
public sealed class BukBlockerReadCaptureTests
{
    internal static readonly int[] EmployeeIds =
    [
        15237, 15267, 15273, 15276, 15281, 15282, 15285, 15298, 15310, 15329,
        15369, 15400, 15412, 15430, 15453, 15458, 15471, 15486, 15621, 15622,
        15624, 15634, 15635, 15715, 15763, 15777, 15786, 15914, 16178, 16270,
        16333, 16469, 16508, 16569, 16995, 17156, 17358, 17754, 17980, 18043,
        18212, 18816, 18952, 19288, 19289, 19806, 21160,
    ];

    [OptInBukReadFact]
    public async Task Capture_blocker_employees_from_buk_with_get_only()
    {
        Assert.Equal("1", Environment.GetEnvironmentVariable("IBR_VACATION_BUK_BLOCKER_READ_CAPTURE"));
        var configured = Environment.GetEnvironmentVariable("IBR_VACATION_CERT_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(configured), "The capture must use the disposable local certification database.");
        var local = new SqlConnectionStringBuilder(configured!);
        Assert.True(IsLocal(local.DataSource), $"Refusing non-local metadata database: {local.DataSource}");
        Assert.StartsWith("ibr_vacation_cert_", local.InitialCatalog, StringComparison.OrdinalIgnoreCase);
        Assert.True(local.IntegratedSecurity);

        var configuration = new ConfigurationBuilder()
            .AddUserSecrets("265b7c5a-23a4-4628-9403-f7536c49a56c")
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = local.ConnectionString,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Critical));
        services.AddSingleton<IConfiguration>(configuration);
        services.AddInfrastructure(configuration, AppContext.BaseDirectory);
        await using var provider = services.BuildServiceProvider();
        var dbFactory = provider.GetRequiredService<IDbContextFactory<IbrDbContext>>();
        int connectionId;
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            connectionId = await db.IntegrationEndpoints.AsNoTracking()
                .Where(row => row.Code == "employees")
                .Select(row => row.ConnectionId)
                .FirstAsync();
        }

        var clientFactory = provider.GetRequiredService<IIntegrationClientFactory>();
        using var client = await clientFactory.CreateAsync(connectionId);
        Assert.NotNull(client.BaseAddress);
        Assert.Equal(Uri.UriSchemeHttps, client.BaseAddress!.Scheme);
        Assert.Equal("ibrlatam.buk.pe", client.BaseAddress.Host);
        Assert.EndsWith("/api/v1/peru/", client.BaseAddress.AbsolutePath, StringComparison.OrdinalIgnoreCase);

        // Test output is workspace-local and ignored by Git; the AppData certification directory
        // is read-only to the runner identity, so evidence stays out of tracked source files.
        var root = Path.Combine(AppContext.BaseDirectory, "certification", "buk-read-blockers-20261214-followup");
        Assert.False(Directory.Exists(root), "Refusing to overwrite previous Buk read evidence.");
        Directory.CreateDirectory(root);
        var manifestPath = Path.Combine(root, "manifest.json");
        Assert.False(File.Exists(manifestPath), "Refusing to overwrite previous Buk read evidence.");

        var captures = new List<EmployeeCapture>();
        foreach (var employeeId in EmployeeIds)
        {
            var capturedAt = DateTimeOffset.UtcNow;
            var employee = await GetAsync(client, $"employees/{employeeId}");
            var employeeStatus = employee.StatusCode == 200
                ? TryReadStatus(employee.Body)
                : null;
            CapturedResponse? earned = null;
            CapturedResponse? available = null;

            if (employeeStatus is "active" or "activo")
            {
                earned = await GetPagedEarnedAsync(client, employeeId);
                available = await GetAsync(client, $"employees/{employeeId}/vacations_available");
            }

            var record = new EmployeeCapture(employeeId, capturedAt, employeeStatus, employee, earned, available);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions);
            var fileName = $"{employeeId}.json";
            var filePath = Path.Combine(root, fileName);
            await File.WriteAllBytesAsync(filePath, bytes);
            captures.Add(record);
        }

        var manifest = new
        {
            capturedAtUtc = DateTimeOffset.UtcNow,
            source = "Buk API; HTTPS allowlist ibrlatam.buk.pe; GET only",
            connectionMetadataDatabase = local.InitialCatalog,
            employeeIds = EmployeeIds,
            employees = captures.Select(capture => new
            {
                capture.EmployeeId,
                capture.EmployeeStatus,
                employeeHttp = capture.Employee.StatusCode,
                earnedHttp = capture.Earned?.StatusCode,
                availableHttp = capture.Available?.StatusCode,
                file = $"{capture.EmployeeId}.json",
                sha256 = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(capture, JsonOptions))),
            }).ToArray(),
        };
        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions(JsonOptions) { WriteIndented = true });
        await File.WriteAllBytesAsync(manifestPath, manifestBytes);

        Console.WriteLine("BUK_BLOCKER_READ_CAPTURE=" + JsonSerializer.Serialize(new
        {
            Folder = root,
            Employees = captures.Count,
            Active = captures.Count(row => row.EmployeeStatus is "active" or "activo"),
            Inactive = captures.Count(row => row.EmployeeStatus is "inactive" or "inactivo"),
            NotFound = captures.Count(row => row.Employee.StatusCode == 404),
            OtherStatuses = captures.Count(row => row.EmployeeStatus is not ("active" or "activo" or "inactive" or "inactivo")
                && row.Employee.StatusCode == 200),
            ManifestSha256 = Convert.ToHexString(SHA256.HashData(manifestBytes)),
        }));
    }

    private static async Task<CapturedResponse> GetAsync(HttpClient client, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        var body = await response.Content.ReadAsStringAsync();
        return new CapturedResponse((int)response.StatusCode, body);
    }

    private static async Task<CapturedResponse> GetPagedEarnedAsync(HttpClient client, int employeeId)
    {
        var pages = new List<string>();
        var first = await GetAsync(client, $"employees/{employeeId}/earned_vacations?page=1&page_size=100");
        pages.Add(first.Body);
        if (first.StatusCode != 200) return first with { Pages = pages };

        using var document = JsonDocument.Parse(first.Body);
        var totalPages = document.RootElement.GetProperty("pagination").GetProperty("total_pages").GetInt32();
        if (totalPages is < 1 or > 100) throw new InvalidDataException($"Invalid Buk page count for {employeeId}.");
        for (var page = 2; page <= totalPages; page++)
        {
            var response = await GetAsync(client, $"employees/{employeeId}/earned_vacations?page={page}&page_size=100");
            pages.Add(response.Body);
            if (response.StatusCode != 200) return response with { Pages = pages };
        }
        return first with { Pages = pages };
    }

    private static string? TryReadStatus(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("status", out var status)
                ? status.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsLocal(string source) =>
        source.Equals("(local)", StringComparison.OrdinalIgnoreCase)
        || source.Equals(".", StringComparison.OrdinalIgnoreCase)
        || source.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || source.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || source.Contains("PEAR-ETR3000058", StringComparison.OrdinalIgnoreCase);

    private sealed record CapturedResponse(int StatusCode, string Body, IReadOnlyList<string>? Pages = null);
    private sealed record EmployeeCapture(int EmployeeId, DateTimeOffset CapturedAtUtc, string? EmployeeStatus,
        CapturedResponse Employee, CapturedResponse? Earned, CapturedResponse? Available);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class OptInBukReadFactAttribute : FactAttribute
{
    public OptInBukReadFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("IBR_VACATION_BUK_BLOCKER_READ_CAPTURE") != "1")
            Skip = "Opt in explicitly with IBR_VACATION_BUK_BLOCKER_READ_CAPTURE=1; sends GET-only requests to Buk.";
    }
}
