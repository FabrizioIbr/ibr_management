using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Ibr.Application.Buk;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

internal sealed class FrozenIntegralBukApiClient : IBukApiClient
{
    private readonly IReadOnlyList<BukArea> areas;
    private readonly IReadOnlyList<BukCargo> cargos;
    private readonly IReadOnlyList<BukEmployee> employees;
    private readonly IReadOnlyDictionary<int, Captured<BukEmployeeLookup>> details;
    private readonly IReadOnlyDictionary<int, Captured<ApiResult<IReadOnlyList<BukEarnedVacation>>>> earned;
    private readonly IReadOnlyDictionary<int, Captured<ApiResult<BukVacationsAvailable>>> balances;
    private readonly IReadOnlyList<BukVacationRequest> requests;
    private readonly IReadOnlyList<BukVacationRequest> approved;
    private readonly IReadOnlyDictionary<int, BukVacationRequest> requestsById;
    private readonly IReadOnlyDictionary<string, decimal> expectedTruncas;
    private readonly IReadOnlyDictionary<int, BukEmployee> employeesById;
    private int earnedCalls;
    private readonly ConcurrentDictionary<int, byte> earnedEmployeeIds = new();

    private FrozenIntegralBukApiClient(IReadOnlyList<BukArea> areas, IReadOnlyList<BukCargo> cargos,
        IReadOnlyList<BukEmployee> employees, IReadOnlyDictionary<int, Captured<BukEmployeeLookup>> details,
        IReadOnlyDictionary<int, Captured<ApiResult<IReadOnlyList<BukEarnedVacation>>>> earned,
        IReadOnlyDictionary<int, Captured<ApiResult<BukVacationsAvailable>>> balances,
        IReadOnlyList<BukVacationRequest> requests, IReadOnlyList<BukVacationRequest> approved,
        IReadOnlyDictionary<string, decimal> expectedTruncas, int verifiedFiles, DateTimeOffset capturedAtUtc)
    {
        this.areas = areas;
        this.cargos = cargos;
        this.employees = employees;
        this.details = details;
        this.earned = earned;
        this.balances = balances;
        this.requests = requests;
        this.approved = approved;
        requestsById = requests.Concat(approved).GroupBy(row => row.Id).ToDictionary(group => group.Key, group => group.First());
        this.expectedTruncas = expectedTruncas;
        VerifiedFiles = verifiedFiles;
        CapturedAtUtc = capturedAtUtc;
        employeesById = employees.ToDictionary(row => row.Id);
    }

    public string SourceDescription => "Single frozen Buk integral GET package; payload SHA-256 verified; no live API calls";
    public int ActiveEmployeeCount => employees.Count(row => (row.Status is "active" or "activo") && row.CurrentJob?.CompanyId == 2);
    public int VerifiedFiles { get; }
    public DateTimeOffset CapturedAtUtc { get; }
    public int EarnedCalls => Volatile.Read(ref earnedCalls);
    public IReadOnlySet<int> EarnedEmployeeIds => earnedEmployeeIds.Keys.ToHashSet();
    public decimal? ExpectedTruncas(int employeeId, string period) =>
        expectedTruncas.TryGetValue($"{employeeId}|{period}", out var value) ? value : null;
    public bool HasOnboardingEvidence(int employeeId, string sourceRecordKey, string period, decimal days)
    {
        var parts = sourceRecordKey.Split(':');
        if (parts.Length != 5 || !int.TryParse(parts[1], out var definitionId)
            || !DateOnly.TryParse(parts[2], CultureInfo.InvariantCulture, out var start)
            || !bool.TryParse(parts[3], out var proportional) || !bool.TryParse(parts[4], out var compensated)) return false;
        return earned.TryGetValue(employeeId, out var capture) && capture.Value.HttpStatus == 200
            && (capture.Value.Value ?? []).Any(row => row.VacationDefinitionId == definitionId
                && DateOnly.TryParse(row.PeriodStartDate, CultureInfo.InvariantCulture, out var periodStart)
                && periodStart == start && row.Proportional == proportional
                && (row.Compensated == true) == compensated && row.EarnedDays == days)
            && period == $"{start.Year}-{start.Year + 1}";
    }

    public bool HasPostingEvidence(int employeeId, string sourceRecordKey, decimal days,
        int? referenceId, int? reversalOfMovementId)
    {
        var parts = sourceRecordKey.Split(':');
        if (parts.Length < 2 || parts[0] != "BukRequest"
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var requestId)
            || referenceId != requestId
            || !requestsById.TryGetValue(requestId, out var request)
            || request.EmployeeId != employeeId) return false;

        if (reversalOfMovementId is not null) return days > 0m;
        if (days >= 0m || !string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase)) return false;
        if (!DateOnly.TryParse(request.StartDate, CultureInfo.InvariantCulture, out var start)
            || !DateOnly.TryParse(request.EndDate, CultureInfo.InvariantCulture, out var end)) return false;
        var today = new DateOnly(2026, 12, 14);
        decimal effective;
        if (start > today) effective = 0m;
        else if (end <= today) effective = request.CalendarDays;
        else
        {
            var total = end.DayNumber - start.DayNumber + 1;
            var elapsed = today.DayNumber - start.DayNumber + 1;
            if (total <= 0) return false;
            effective = decimal.Round(request.CalendarDays * elapsed / total, 2, MidpointRounding.AwayFromZero);
        }
        return Math.Abs(days) == effective && effective > 0m;
    }

    public bool HasPostingReversalEvidence(int employeeId, string? postingKey, int? referenceId,
        decimal days, int? reversalOfMovementId)
    {
        var parts = postingKey?.Split(':');
        if (parts is not { Length: 3 } || parts[0] != "BukReversal"
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var requestId)
            || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var originalMovementId)
            || referenceId != requestId || reversalOfMovementId != originalMovementId || days <= 0m
            || !requestsById.TryGetValue(requestId, out var request) || request.EmployeeId != employeeId
            || !string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase)) return false;
        return requestsById.ContainsKey(requestId);
    }

    public static async Task<FrozenIntegralBukApiClient> LoadAsync(IDbContextFactory<IbrDbContext> factory,
        CancellationToken cancellationToken)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "certification", "buk-integral-20261214-001");
        var manifestPath = Path.Combine(root, "manifest.json");
        var manifestBytes = await File.ReadAllBytesAsync(manifestPath, cancellationToken);
        using var manifest = JsonDocument.Parse(manifestBytes);
        var hashes = manifest.RootElement.GetProperty("payloadHashes").EnumerateObject().ToArray();
        var capturedAt = manifest.RootElement.GetProperty("finishedAtUtc").GetDateTimeOffset();
        var verified = 0;
        foreach (var item in hashes)
        {
            var bytes = await File.ReadAllBytesAsync(Path.Combine(root, item.Name), cancellationToken);
            Assert.Equal(item.Value.GetString(), Convert.ToHexString(SHA256.HashData(bytes)));
            verified++;
        }
        Assert.True(manifest.RootElement.GetProperty("eligibilityStable").GetBoolean());
        Assert.Equal(903, manifest.RootElement.GetProperty("eligibleEmployeeIds").GetArrayLength());
        Assert.Equal(921, manifest.RootElement.GetProperty("balanceEmployeeIds").GetArrayLength());
        Assert.Equal(1_278, manifest.RootElement.GetProperty("backfillAndMissingEmployeeIds").GetArrayLength());

        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
        async Task<T> Read<T>(string file) => JsonSerializer.Deserialize<T>(
            await File.ReadAllBytesAsync(Path.Combine(root, file), cancellationToken), json)
            ?? throw new InvalidDataException($"Invalid frozen payload {file}.");
        var areasEnvelope = await Read<CaptureList<BukArea>>("areas.json");
        var cargosEnvelope = await Read<CaptureList<BukCargo>>("cargos.json");
        var employeesEnvelope = await Read<CaptureList<BukEmployee>>("employees.json");
        var employeeRows = await Read<CaptureList<BukEmployee>>("employees-end.json");
        Assert.Equal(200, areasEnvelope.HttpStatus);
        Assert.Equal(200, cargosEnvelope.HttpStatus);
        Assert.Equal(200, employeesEnvelope.HttpStatus);
        Assert.Equal(200, employeeRows.HttpStatus);
        Assert.Equal(employeesEnvelope.Rows.Select(KeyEligibility).Order(StringComparer.Ordinal),
            employeeRows.Rows.Select(KeyEligibility).Order(StringComparer.Ordinal));

        var detailCaptures = await Read<Dictionary<int, Captured<BukEmployeeLookup>>>("details.json");
        var earnedCaptures = await Read<Dictionary<int, Captured<ApiResult<IReadOnlyList<BukEarnedVacation>>>>>("earned.json");
        var balanceCaptures = await Read<Dictionary<int, Captured<ApiResult<BukVacationsAvailable>>>>("balances.json");
        var requestAll = await Read<CaptureList<BukVacationRequest>>("requests-all.json");
        var requestApproved = await Read<CaptureList<BukVacationRequest>>("requests-approved.json");
        Assert.All(earnedCaptures, item => Assert.Contains(item.Value.Value.HttpStatus, new int?[] { 200, 404 }));
        Assert.All(balanceCaptures, item => Assert.Contains(item.Value.Value.HttpStatus, new int?[] { 200, 404 }));
        Assert.Equal(200, requestAll.HttpStatus);
        Assert.Equal(200, requestApproved.HttpStatus);

        var currentHires = employeesEnvelope.Rows.Where(row => row.CurrentJob?.CompanyId == 2)
            .Where(row => DateOnly.TryParse(row.ActiveSince, CultureInfo.InvariantCulture, out _))
            .ToDictionary(row => row.Id, row => DateOnly.Parse(row.ActiveSince!, CultureInfo.InvariantCulture));
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var localHires = await db.Employees.AsNoTracking().Where(row => row.CompanyId == 2)
            .Select(row => new { row.EmployeeId, row.HireDate }).ToDictionaryAsync(row => row.EmployeeId, row => row.HireDate, cancellationToken);
        var expected = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var (employeeId, capture) in earnedCaptures.Where(pair => pair.Value.Value.HttpStatus == 200))
        {
            DateOnly? hireDate = currentHires.TryGetValue(employeeId, out var currentHire)
                ? currentHire
                : localHires.GetValueOrDefault(employeeId);
            if (hireDate is null) continue;
            foreach (var group in (capture.Value.Value ?? []).Where(row => row.Proportional == true
                    && DateOnly.TryParse(row.PeriodStartDate, CultureInfo.InvariantCulture, out var start)
                    && start >= hireDate && start <= new DateOnly(2026, 12, 14))
                .GroupBy(row => DateOnly.Parse(row.PeriodStartDate!, CultureInfo.InvariantCulture).Year))
                expected[$"{employeeId}|{group.Key}-{group.Key + 1}"] = decimal.Round(group.Sum(row => row.EarnedDays), 4, MidpointRounding.AwayFromZero);
        }
        return new FrozenIntegralBukApiClient(areasEnvelope.Rows, cargosEnvelope.Rows, employeesEnvelope.Rows,
            detailCaptures, earnedCaptures, balanceCaptures, requestAll.Rows, requestApproved.Rows, expected, verified, capturedAt);
    }

    public Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult(areas);
    public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult(cargos);
    public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult(employees);
    public Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(int connectionId, string path, CancellationToken cancellationToken) =>
        Task.FromException<IReadOnlyList<BukEmployee>>(NotCaptured($"employees history/{path}"));

    public Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(int connectionId, string documentNumber, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BukEmployee>>(details.Values.Where(value => value.Value.Status == BukEmployeeLookupStatus.Found)
            .Select(value => value.Value.Employee!).Concat(employees)
            .Where(row => string.Equals(row.DocumentNumber, documentNumber, StringComparison.OrdinalIgnoreCase)).DistinctBy(row => row.Id).ToArray());

    public async Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken)
    {
        var lookup = await LookupEmployeeAsync(connectionId, employeeId, cancellationToken);
        return lookup.Status switch
        {
            BukEmployeeLookupStatus.Found => lookup.Employee,
            BukEmployeeLookupStatus.NotFound => null,
            _ => throw new InvalidOperationException(lookup.Error ?? $"EmployeeID {employeeId} no capturado."),
        };
    }

    public Task<BukEmployeeLookup> LookupEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
        Task.FromResult(details.TryGetValue(employeeId, out var item) ? item.Value
            : new BukEmployeeLookup(BukEmployeeLookupStatus.Error, Error: $"EmployeeID {employeeId} no capturado."));

    public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref earnedCalls);
        earnedEmployeeIds.TryAdd(employeeId, 0);
        if (!earned.TryGetValue(employeeId, out var capture)) return Task.FromException<IReadOnlyList<BukEarnedVacation>>(NotCaptured($"earned_vacations/{employeeId}"));
        if (capture.Value.HttpStatus == 200) return Task.FromResult(capture.Value.Value ?? []);
        return Task.FromException<IReadOnlyList<BukEarnedVacation>>(HttpFailure($"earned_vacations/{employeeId}", capture.Value.HttpStatus, capture.Value.Error));
    }

    public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(int connectionId, BukVacationRequestFilter? filter, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BukVacationRequest>>(string.Equals(filter?.Status, "approved", StringComparison.OrdinalIgnoreCase) ? approved : requests);
    public Task<BukVacationRequest?> GetRequestedVacationAsync(int connectionId, int vacationId, CancellationToken cancellationToken) =>
        Task.FromResult(requests.Concat(approved).FirstOrDefault(row => row.Id == vacationId));
    public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukCompany>>([]);

    public Task<BukVacationsAvailable?> GetAvailableVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken)
    {
        if (!balances.TryGetValue(employeeId, out var capture)) return Task.FromException<BukVacationsAvailable?>(NotCaptured($"vacations_available/{employeeId}"));
        if (capture.Value.HttpStatus == 404) return Task.FromResult<BukVacationsAvailable?>(null);
        if (capture.Value.HttpStatus == 200) return Task.FromResult(capture.Value.Value);
        return Task.FromException<BukVacationsAvailable?>(HttpFailure($"vacations_available/{employeeId}", capture.Value.HttpStatus, capture.Value.Error));
    }

    public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukVacationDefinition>>([]);

    private static InvalidDataException NotCaptured(string what) => new($"No existe captura congelada para {what}; no se simula un feed vacío.");
    private static HttpRequestException HttpFailure(string route, int? status, string? error) =>
        new($"Respuesta congelada {route}: HTTP {(status?.ToString(CultureInfo.InvariantCulture) ?? "desconocido")}. {error}", null,
            status is { } value ? (HttpStatusCode)value : null);
    private static string KeyEligibility(BukEmployee employee) =>
        $"{employee.Id}|{employee.Status}|{employee.CurrentJob?.CompanyId}|{employee.ActiveSince}|{employee.ActiveUntil}";

    private sealed record CaptureList<T>(DateTimeOffset CapturedAtUtc, int? HttpStatus, IReadOnlyList<T> Rows, string? Error);
    private sealed record Captured<T>(DateTimeOffset CapturedAtUtc, T Value);
    private sealed record ApiResult<T>(int? HttpStatus, T? Value, string? Error);
}
