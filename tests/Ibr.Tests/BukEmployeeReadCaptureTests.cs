using System.Security.Cryptography;
using System.Text.Json;
using Ibr.Application.Integrations;
using Ibr.Infrastructure;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ibr.Tests;

/// <summary>Read-only Buk capture used to replay the real employee sync on a local clone.</summary>
public sealed class BukEmployeeReadCaptureTests
{
    [OptInBukEmployeeReadFact]
    public async Task Capture_employee_sync_inputs_from_buk_with_get_only()
    {
        Assert.Equal("1", Environment.GetEnvironmentVariable("IBR_VACATION_BUK_EMPLOYEE_READ_CAPTURE"));
        var configured = Environment.GetEnvironmentVariable("IBR_VACATION_CERT_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(configured));
        var local = new SqlConnectionStringBuilder(configured!);
        Assert.True(IsLocal(local.DataSource));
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
        var factory = provider.GetRequiredService<IDbContextFactory<IbrDbContext>>();
        int connectionId;
        await using (var db = await factory.CreateDbContextAsync())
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

        var root = Path.Combine(AppContext.BaseDirectory, "certification", "buk-read-employees-20261214-followup");
        Assert.False(Directory.Exists(root), "Refusing to overwrite prior employee response capture.");
        Directory.CreateDirectory(root);
        // Resolve the existing typed client through the registered infrastructure service provider.
        var bukApi = provider.GetRequiredService<IBukApiClient>();
        var areas = await bukApi.GetAreasAsync(connectionId, CancellationToken.None);
        var cargos = await bukApi.GetCargosAsync(connectionId, CancellationToken.None);
        var employees = await bukApi.GetEmployeesAsync(connectionId, CancellationToken.None);
        Assert.NotEmpty(employees);

        var files = new Dictionary<string, string>();
        foreach (var (name, value) in new (string, object)[]
        {
            ("areas.json", areas), ("cargos.json", cargos), ("employees.json", employees),
        })
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
            await File.WriteAllBytesAsync(Path.Combine(root, name), bytes);
            files[name] = Convert.ToHexString(SHA256.HashData(bytes));
        }
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            capturedAtUtc = DateTimeOffset.UtcNow,
            source = "Buk API; HTTPS allowlist ibrlatam.buk.pe; typed client GET only",
            connectionMetadataDatabase = local.InitialCatalog,
            areaCount = areas.Count,
            cargoCount = cargos.Count,
            employeeCount = employees.Count,
            activeCount = employees.Count(employee => employee.Status is "active" or "activo"),
            files,
        }, new JsonSerializerOptions(JsonOptions) { WriteIndented = true });
        await File.WriteAllBytesAsync(Path.Combine(root, "manifest.json"), manifest);
        Console.WriteLine("BUK_EMPLOYEE_READ_CAPTURE=" + JsonSerializer.Serialize(new
        {
            Folder = root,
            Areas = areas.Count,
            Cargos = cargos.Count,
            Employees = employees.Count,
            Active = employees.Count(employee => employee.Status is "active" or "activo"),
            ManifestSha256 = Convert.ToHexString(SHA256.HashData(manifest)),
        }));
    }

    private static bool IsLocal(string source) => source.Equals("(local)", StringComparison.OrdinalIgnoreCase)
        || source.Equals(".", StringComparison.OrdinalIgnoreCase)
        || source.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || source.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || source.Contains("PEAR-ETR3000058", StringComparison.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class OptInBukEmployeeReadFactAttribute : FactAttribute
{
    public OptInBukEmployeeReadFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("IBR_VACATION_BUK_EMPLOYEE_READ_CAPTURE") != "1")
            Skip = "Opt in explicitly with IBR_VACATION_BUK_EMPLOYEE_READ_CAPTURE=1; sends GET-only requests to Buk.";
    }
}
