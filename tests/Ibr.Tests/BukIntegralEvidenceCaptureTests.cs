using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Ibr.Application.Buk;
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

/// <summary>One GET-only Buk package for a normalized local-copy certification replay.</summary>
public sealed class BukIntegralEvidenceCaptureTests
{
    [OptInIntegralBukCaptureFact]
    public async Task Capture_integral_buk_evidence_get_only()
    {
        Assert.Equal("1", Environment.GetEnvironmentVariable("IBR_VACATION_INTEGRAL_CAPTURE"));
        var connectionText = Environment.GetEnvironmentVariable("IBR_VACATION_CERT_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(connectionText));
        var sql = new SqlConnectionStringBuilder(connectionText!);
        Assert.True(IsLocal(sql.DataSource), $"Refusing non-local metadata SQL target: {sql.DataSource}");
        Assert.StartsWith("ibr_vacation_cert_", sql.InitialCatalog, StringComparison.OrdinalIgnoreCase);
        Assert.True(sql.IntegratedSecurity);

        var configuration = new ConfigurationBuilder()
            .AddUserSecrets("265b7c5a-23a4-4628-9403-f7536c49a56c")
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = sql.ConnectionString })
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
                .Where(row => row.Code == "employees").Select(row => row.ConnectionId).FirstAsync();
        }
        using var http = await provider.GetRequiredService<IIntegrationClientFactory>().CreateAsync(connectionId);
        Assert.NotNull(http.BaseAddress);
        Assert.Equal("https", http.BaseAddress!.Scheme, ignoreCase: true);
        Assert.Equal("ibrlatam.buk.pe", http.BaseAddress.Host, ignoreCase: true);
        Assert.EndsWith("/api/v1/peru/", http.BaseAddress.AbsolutePath, StringComparison.OrdinalIgnoreCase);
        var api = provider.GetRequiredService<IBukApiClient>();
        var startedAt = DateTimeOffset.UtcNow;
        var referenceDate = new DateOnly(2026, 12, 14);
        const int companyId = 2;

        var areas = await CaptureAsync("organization/areas?status=both", () => api.GetAreasAsync(connectionId, default));
        var cargos = await CaptureAsync("roles", () => api.GetCargosAsync(connectionId, default));
        var employees = await CaptureAsync("employees/active", () => api.GetEmployeesAsync(connectionId, default));
        Assert.NotEmpty(employees.Rows);
        var roster = employees.Rows;

        var localState = await ReadLocalStateAsync(factory, companyId, referenceDate);
        var feedIds = roster.Where(employee => employee.CurrentJob?.CompanyId == companyId)
            .Select(employee => employee.Id).ToHashSet();
        var statusActive = roster.Where(IsBukActive).ToArray();
        var currentEligible = statusActive.Where(employee => employee.CurrentJob?.CompanyId == companyId
            && (ParseDate(employee.ActiveSince) is not { } hireDate || hireDate <= referenceDate))
            .Select(employee => employee.Id);
        var localEligible = localState.Employees.Where(employee => employee.Status == "activo"
            && (employee.HireDate is null || employee.HireDate <= referenceDate)).Select(employee => employee.EmployeeId);
        var earnedIds = currentEligible.Concat(localEligible).Distinct().Order().ToArray();
        var balanceIds = statusActive.Where(employee => employee.CurrentJob?.CompanyId == companyId)
            .Select(employee => employee.Id).Concat(localState.Employees
                .Where(employee => employee.Status == "activo").Select(employee => employee.EmployeeId))
            .Distinct().Order().ToArray();
        var detailIds = localState.BackfillIds.Concat(localState.Employees
                .Where(employee => employee.Status == "activo" && !feedIds.Contains(employee.EmployeeId))
                .Select(employee => employee.EmployeeId))
            .Distinct().Order().ToArray();

        var details = new ConcurrentDictionary<int, Captured<BukEmployeeLookup>>();
        await Parallel.ForEachAsync(detailIds, new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (id, token) =>
        {
            var time = DateTimeOffset.UtcNow;
            try { details[id] = new(time, await api.LookupEmployeeAsync(connectionId, id, token)); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                details[id] = new(time, new BukEmployeeLookup(BukEmployeeLookupStatus.Error,
                    Error: $"{exception.GetType().Name}: {exception.Message}"));
            }
        });

        var earned = new ConcurrentDictionary<int, Captured<ApiResult<IReadOnlyList<BukEarnedVacation>>>>();
        await Parallel.ForEachAsync(earnedIds, new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (id, token) =>
        {
            var time = DateTimeOffset.UtcNow;
            try { earned[id] = new(time, new(200, await api.GetEarnedVacationsAsync(connectionId, id, token), null)); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                earned[id] = new(time, ApiResult<IReadOnlyList<BukEarnedVacation>>.FromException(exception));
            }
        });

        var balances = new ConcurrentDictionary<int, Captured<ApiResult<BukVacationsAvailable>>>();
        await Parallel.ForEachAsync(balanceIds, new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (id, token) =>
        {
            var time = DateTimeOffset.UtcNow;
            try
            {
                var value = await api.GetAvailableVacationsAsync(connectionId, id, token);
                balances[id] = new(time, new(value is null ? 404 : 200, value, null));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                balances[id] = new(time, ApiResult<BukVacationsAvailable>.FromException(exception));
            }
        });

        var requestAll = await CaptureAsync("vacations/requested", () => api.GetRequestedVacationsAsync(connectionId, null, default));
        var requestApproved = await CaptureAsync("vacations/requested?status=approved",
            () => api.GetRequestedVacationsAsync(connectionId, new BukVacationRequestFilter(Status: "approved"), default));
        var employeesEnd = await CaptureAsync("employees/active (coverage recheck)", () => api.GetEmployeesAsync(connectionId, default));
        var startHash = EligibilityHash(roster, companyId);
        var endHash = EligibilityHash(employeesEnd.Rows, companyId);
        Assert.Equal(startHash, endHash);

        var root = Path.Combine(AppContext.BaseDirectory, "certification", "buk-integral-20261214-001");
        Assert.False(Directory.Exists(root), "Refusing to overwrite a frozen Buk package.");
        Directory.CreateDirectory(root);
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        async Task WriteAsync(string name, object value)
        {
            var path = Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
            await File.WriteAllBytesAsync(path, bytes);
            hashes[name] = Convert.ToHexString(SHA256.HashData(bytes));
        }

        await WriteAsync("areas.json", areas);
        await WriteAsync("cargos.json", cargos);
        await WriteAsync("employees.json", employees);
        await WriteAsync("employees-end.json", employeesEnd);
        await WriteAsync("details.json", details.OrderBy(pair => pair.Key).ToDictionary(pair => pair.Key, pair => pair.Value));
        await WriteAsync("earned.json", earned.OrderBy(pair => pair.Key).ToDictionary(pair => pair.Key, pair => pair.Value));
        await WriteAsync("balances.json", balances.OrderBy(pair => pair.Key).ToDictionary(pair => pair.Key, pair => pair.Value));
        await WriteAsync("requests-all.json", requestAll);
        await WriteAsync("requests-approved.json", requestApproved);

        var manifest = new
        {
            startedAtUtc = startedAt,
            finishedAtUtc = DateTimeOffset.UtcNow,
            source = "Buk HTTPS ibrlatam.buk.pe; typed client GET only",
            metadataDatabase = sql.InitialCatalog,
            referenceDate,
            companyId,
            areaCount = areas.Rows.Count,
            areaStatus = areas.HttpStatus,
            cargoCount = cargos.Rows.Count,
            cargoStatus = cargos.HttpStatus,
            employeeCount = roster.Count,
            employeeStatus = employees.HttpStatus,
            eligibleEmployeeIds = earnedIds,
            balanceEmployeeIds = balanceIds,
            backfillAndMissingEmployeeIds = detailIds,
            localFutureHireCount = localState.FutureHireCount,
            feedFutureHireCount = statusActive.Count(employee => employee.CurrentJob?.CompanyId == companyId
                && ParseDate(employee.ActiveSince) is { } hireDate && hireDate > referenceDate),
            startEligibilitySha256 = startHash,
            endEligibilitySha256 = endHash,
            eligibilityStable = startHash == endHash,
            detailCoverage = new { total = details.Count, found = details.Values.Count(value => value.Value.Status == BukEmployeeLookupStatus.Found), notFound = details.Values.Count(value => value.Value.Status == BukEmployeeLookupStatus.NotFound), errors = details.Values.Count(value => value.Value.Status == BukEmployeeLookupStatus.Error) },
            earnedCoverage = new { total = earned.Count, http200 = earned.Values.Count(value => value.Value.HttpStatus == 200), notFound = earned.Values.Count(value => value.Value.HttpStatus == 404), errors = earned.Values.Count(value => value.Value.HttpStatus is not (200 or 404)) },
            balanceCoverage = new { total = balances.Count, http200 = balances.Values.Count(value => value.Value.HttpStatus == 200), notFound = balances.Values.Count(value => value.Value.HttpStatus == 404), errors = balances.Values.Count(value => value.Value.HttpStatus is not (200 or 404)) },
            requestsAll = new { requestAll.HttpStatus, count = requestAll.Rows.Count },
            requestsApproved = new { requestApproved.HttpStatus, count = requestApproved.Rows.Count },
            payloadHashes = hashes,
        };
        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions(JsonOptions) { WriteIndented = true });
        await File.WriteAllBytesAsync(Path.Combine(root, "manifest.json"), manifestBytes);
        Console.WriteLine("BUK_INTEGRAL_PACKAGE=" + JsonSerializer.Serialize(new
        {
            root, employees = roster.Count, eligible = earnedIds.Length, balances = balanceIds.Length,
            details = details.Count, earned200 = earned.Values.Count(value => value.Value.HttpStatus == 200),
            balance200 = balances.Values.Count(value => value.Value.HttpStatus == 200),
            requests = requestAll.Rows.Count, eligibilityStable = startHash == endHash,
            manifestSha256 = Convert.ToHexString(SHA256.HashData(manifestBytes)),
        }));
    }

    private static async Task<CaptureList<T>> CaptureAsync<T>(string path, Func<Task<IReadOnlyList<T>>> request)
    {
        var capturedAt = DateTimeOffset.UtcNow;
        try { return new(capturedAt, 200, await request(), null); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new(capturedAt, (exception as HttpRequestException)?.StatusCode is { } status ? (int)status : null,
                [], $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    private static async Task<LocalState> ReadLocalStateAsync(IDbContextFactory<IbrDbContext> factory, int companyId, DateOnly date)
    {
        await using var db = await factory.CreateDbContextAsync();
        var employees = await db.Employees.AsNoTracking().Where(row => row.CompanyId == companyId)
            .Select(row => new LocalEmployee(row.EmployeeId, row.Status, row.HireDate, row.DocumentNumber)).ToListAsync();
        var backfill = await db.Employees.AsNoTracking().Where(row => (row.MotivoCese == null
                || (row.MotivoCese != "InactivoDetectado" && row.MotivoCese != "Inexistente"))
            && (row.FechaCese == null || row.MotivoCese == null || row.TipoContrato == null || row.RegimenLaboral == null
                || row.JornadaHorasSemana == null || row.DiasLaboralesSemana == null || row.DiasLaboralesDetalle == null
                || row.VacacionesProgresivasDesde == null || row.DocumentNumber == null || row.Departamento == null))
            .Select(row => row.EmployeeId).Order().ToArrayAsync();
        var future = employees.Count(row => row.Status == "activo" && row.HireDate > date);
        return new(employees, backfill, future);
    }

    private static bool IsBukActive(BukEmployee employee) =>
        employee.Status is { } status && (status.Equals("active", StringComparison.OrdinalIgnoreCase)
            || status.Equals("activo", StringComparison.OrdinalIgnoreCase)) && string.IsNullOrWhiteSpace(employee.ActiveUntil);

    private static DateOnly? ParseDate(string? value) => DateOnly.TryParse(value, CultureInfo.InvariantCulture, out var date) ? date : null;
    private static string EligibilityHash(IEnumerable<BukEmployee> rows, int companyId)
    {
        var stable = rows.Where(employee => IsBukActive(employee) && employee.CurrentJob?.CompanyId == companyId)
            .Select(employee => $"{employee.Id}|{employee.ActiveSince}|{employee.ActiveUntil}|{employee.Status}")
            .Order(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", stable))));
    }

    private static bool IsLocal(string source) => source.Equals("(local)", StringComparison.OrdinalIgnoreCase)
        || source.Equals(".", StringComparison.OrdinalIgnoreCase) || source.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || source.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) || source.Contains("PEAR-ETR3000058", StringComparison.OrdinalIgnoreCase);

    private sealed record Captured<T>(DateTimeOffset CapturedAtUtc, T Value);
    private sealed record ApiResult<T>(int? HttpStatus, T? Value, string? Error)
    {
        public static ApiResult<T> FromException(Exception exception) => new(
            (exception as HttpRequestException)?.StatusCode is { } status ? (int)status : null,
            default, $"{exception.GetType().Name}: {exception.Message}");
    }
    private sealed record CaptureList<T>(DateTimeOffset CapturedAtUtc, int? HttpStatus, IReadOnlyList<T> Rows, string? Error);
    private sealed record LocalEmployee(int EmployeeId, string? Status, DateOnly? HireDate, string? DocumentNumber);
    private sealed record LocalState(IReadOnlyList<LocalEmployee> Employees, int[] BackfillIds, int FutureHireCount);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class OptInIntegralBukCaptureFactAttribute : FactAttribute
{
    public OptInIntegralBukCaptureFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("IBR_VACATION_INTEGRAL_CAPTURE") != "1")
            Skip = "Set IBR_VACATION_INTEGRAL_CAPTURE=1 for a GET-only Buk evidence capture.";
    }
}
