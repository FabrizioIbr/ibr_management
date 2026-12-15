using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Ibr.Application.Buk;
using Ibr.Application.Integrations;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

/// <summary>
/// Full-data certification restricted to a disposable local clone. It creates no scheduler,
/// HTTP client, secret resolver, email dispatcher, or production connection.
/// </summary>
public sealed class VacationPhase3LocalCopyCertificationTests
{
    [LocalVacationCopyFact]
    public async Task Historical_blocker_ids_fail_v2_only_because_they_have_no_eligible_identity_or_ledger_evidence()
    {
        var configured = Environment.GetEnvironmentVariable("IBR_VACATION_CERT_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(configured));
        var connection = new SqlConnectionStringBuilder(configured!);
        Assert.True(IsLocal(connection.DataSource));
        Assert.StartsWith("ibr_vacation_cert_", connection.InitialCatalog, StringComparison.OrdinalIgnoreCase);
        Assert.True(connection.IntegratedSecurity);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(connection.ConnectionString).Options;
        var ids = BukBlockerReadCaptureTests.EmployeeIds;
        Assert.Equal(47, ids.Length);

        await using var db = new IbrDbContext(options);
        var employees = await db.Employees.AsNoTracking().Where(row => ids.Contains(row.EmployeeId))
            .Select(row => new { row.EmployeeId, row.Status }).ToListAsync();
        Assert.Equal(47, employees.Count);
        Assert.Equal(46, employees.Count(row => row.Status == "inactivo"));
        Assert.Equal(1, employees.Count(row => row.Status == "pendiente"));
        Assert.DoesNotContain(employees, row => row.Status == "activo");
        Assert.Equal(0, await db.EmployeePeriods.AsNoTracking().CountAsync(row => ids.Contains(row.EmployeeId)));
        Assert.Equal(0, await db.VacationMovements.AsNoTracking().CountAsync(row => ids.Contains(row.EmployeeId)
            && row.State == VacationMovementState.Vigente));
        Assert.Equal(0, await db.LedgerFinales.AsNoTracking().CountAsync(row => ids.Contains(row.EmployeeId) && row.IsCurrent));
        Assert.Equal(71, await db.VacationRequests.AsNoTracking().CountAsync(row => ids.Contains(row.EmployeeId)));
        Assert.Equal(0, await db.VacationConsolidationEvidences.AsNoTracking().CountAsync(row =>
            ids.Contains(row.EmployeeId) && row.IntegrationRunId == 175));

        var snapshot = await new OfficialV2PlanningLedgerReader(
                new FixedClock(new DateTimeOffset(2026, 12, 15, 0, 23, 44, TimeSpan.Zero)))
            .LoadAsync(db, ids, new DateOnly(2026, 12, 14));
        Assert.Equal(ids.Length, snapshot.BlockedEmployees.Count);
        Assert.All(ids, id => Assert.Contains(id, snapshot.BlockedEmployees));

        var manifestPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "iBr", "Ekos", "certification", "buk-read-20261214", "manifest.json");
        using var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(manifestPath));
        var capturedFileNames = manifest.RootElement.GetProperty("employeeFileSha256")
            .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(ids, id => Assert.DoesNotContain($"{id}.json", capturedFileNames));
    }

    [Fact]
    public void Frozen_fixture_distinguishes_empty_not_found_error_and_missing_response()
    {
        var earnedStatuses = new Dictionary<int, int>
        {
            [1] = (int)HttpStatusCode.OK,
            [2] = (int)HttpStatusCode.NotFound,
            [3] = (int)HttpStatusCode.ServiceUnavailable,
        };
        var earned = new Dictionary<int, IReadOnlyList<BukEarnedVacation>> { [1] = [] };

        Assert.Empty(ResolveCapturedEarned(1, earnedStatuses, earned));
        var missingEarned = Assert.Throws<InvalidDataException>(() =>
            ResolveCapturedEarned(4, earnedStatuses, earned));
        Assert.Contains("no se simula un feed vacío", missingEarned.Message);
        Assert.Equal(HttpStatusCode.NotFound, Assert.Throws<HttpRequestException>(() =>
            ResolveCapturedEarned(2, earnedStatuses, earned)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, Assert.Throws<HttpRequestException>(() =>
            ResolveCapturedEarned(3, earnedStatuses, earned)).StatusCode);

        var balanceStatuses = new Dictionary<int, int>
        {
            [1] = (int)HttpStatusCode.OK,
            [2] = (int)HttpStatusCode.NotFound,
            [3] = (int)HttpStatusCode.ServiceUnavailable,
        };
        var balances = new Dictionary<int, BukVacationsAvailable>
        {
            [1] = new() { EmployeeId = 1, Vacations = [] },
        };
        var unavailable = new HashSet<int> { 2 };

        Assert.Empty(ResolveCapturedBalance(1, balanceStatuses, balances, unavailable)!.Vacations!);
        Assert.Null(ResolveCapturedBalance(2, balanceStatuses, balances, unavailable));
        var missingBalance = Assert.Throws<InvalidDataException>(() =>
            ResolveCapturedBalance(4, balanceStatuses, balances, unavailable));
        Assert.Contains("no se simula un feed vacío", missingBalance.Message);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, Assert.Throws<HttpRequestException>(() =>
            ResolveCapturedBalance(3, balanceStatuses, balances, unavailable)).StatusCode);
    }

    [LocalVacationCopyFact]
    public async Task Full_vacation_flow_is_repeatable_and_never_leaves_the_local_clone()
    {
        var configured = Environment.GetEnvironmentVariable("IBR_VACATION_CERT_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(configured), "Set IBR_VACATION_CERT_CONNECTION to the disposable local certification database.");
        var connection = new SqlConnectionStringBuilder(configured!) { ApplicationName = "IbrVacationFocusedCertification" };
        Assert.True(IsLocal(connection.DataSource), $"Refusing non-local SQL target: {connection.DataSource}");
        Assert.StartsWith("ibr_vacation_cert_", connection.InitialCatalog, StringComparison.OrdinalIgnoreCase);
        Assert.True(connection.IntegratedSecurity, "The local copy must use Windows authentication.");
        Assert.True(connection.Encrypt, "Certification requires encrypted SQL transport.");

        var commands = new SqlCommandCounter();
        var options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlServer(connection.ConnectionString)
            .AddInterceptors(commands)
            .Options;
        var factory = new TestDbContextFactory(options);
        var api = await FrozenIntegralBukApiClient.LoadAsync(factory, CancellationToken.None);
        var clock = new FixedClock(api.CapturedAtUtc);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Vacations:DefinitionsCache:Enabled"] = "false",
            ["Vacations:PriorizarLegales"] = "true",
        }).Build();
        var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var syncLogs = new SanitizedLogSink();
        var feedCoordinator = new VacationBukFeedCoordinator(factory);
        var movementService = new VacationMovementService(factory, VacationSystemWriteGuard.Instance, clock);
        var stateService = new VacationConsolidationStateService(factory, clock, feedCoordinator);
        var definitionCache = new VacationDefinitionCache(memoryCache, factory, configuration);
        var postingCore = new BukVacationLedgerPostingService(
            factory,
            new VacationFifoProposalService(factory, configuration, clock),
            movementService,
            clock,
            Options.Create(new VacationBukLedgerOptions { Enabled = true, DryRun = false, MaxRequests = 250 }));
        var recordingPosting = new RecordingPostingService(postingCore);
        var sync = new VacationSyncService(
            factory,
            api,
            Options.Create(new BukOptions { CompanyId = 2, MaxDegreeOfParallelism = 5, RequestsPerSecond = 1000 }),
            new SanitizedTestLogger<VacationSyncService>(syncLogs),
            clock,
            movementService,
            Options.Create(new VacationBukLedgerOptions { Enabled = true, DryRun = false, MaxRequests = 250 }),
            recordingPosting,
            feedCoordinator,
            stateService,
            definitionCache,
            new FunctionalCacheRefreshSignal(memoryCache));

        int flowId;
        await using (var db = new IbrDbContext(options))
        {
            var flow = await db.IntegrationFlows.Include(item => item.Steps)
                .SingleAsync(item => item.Name == "Sincronización integral Buk");
            Assert.True(flow.AllowManualRun);
            var orderedSteps = flow.Steps.OrderBy(step => step.StepOrder).ToArray();
            Assert.Equal(2, orderedSteps.Length);
            var endpointCodes = await db.IntegrationEndpoints
                .Where(endpoint => orderedSteps.Select(step => step.EndpointId).Contains(endpoint.EndpointId))
                .ToDictionaryAsync(endpoint => endpoint.EndpointId, endpoint => endpoint.Code);
            var codes = orderedSteps.Select(step => endpointCodes[step.EndpointId]).ToArray();
            Assert.Equal(new[] { "employees", "vacations" }, codes);
            flowId = flow.FlowId;

        }

        var employeeSync = new BukSyncService(
            factory,
            api,
            Options.Create(new BukOptions
            {
                CompanyId = 2,
                EmployeeDetailDelayMilliseconds = 0,
                MissingSyncsBeforeInactive = 3,
                MaxMissingRatio = 0.05,
                MaxDegreeOfParallelism = 4,
                RequestsPerSecond = 1000,
            }),
            NullLogger<BukSyncService>.Instance,
            clock);
        var employeeStep = new BukEmployeesJob(employeeSync);
        var vacationJob = new BukVacationsJob(sync);
        var runner = new IntegrationRunner(factory, [employeeStep, vacationJob], clock, NullLogger<IntegrationRunner>.Instance);
        var flowRunner = new IntegrationFlowRunner(factory, runner, clock, NullLogger<IntegrationFlowRunner>.Instance);

        var before = await CaptureAsync(connection.ConnectionString, options);
        Assert.Equal(2_290, before.Tables[nameof(VacationLedgerFinal)].Count);
        Assert.Equal(15_380, before.Tables[nameof(VacationMovement)].Count);
        Assert.Equal(9_218, before.Tables[nameof(IndicatorSnapshot)].Count);
        var initialFutureHireIds = await ReadFutureHireIdsAsync(factory, new DateOnly(2026, 12, 14));
        var inactiveLedgerRightsIds = await ReadInactiveLedgerRightsIdsAsync(factory);
        var inactiveMovementIds = await ReadInactiveLinkedMovementIdsAsync(factory);
        Assert.Equal(23, initialFutureHireIds.Length);
        Assert.Equal(42, inactiveLedgerRightsIds.Length);
        Assert.Equal(38, inactiveMovementIds.Length);

        commands.Reset();
        var firstTimer = System.Diagnostics.Stopwatch.StartNew();
        var first = await flowRunner.RunAsync(flowId, IntegrationTrigger.Manual);
        firstTimer.Stop();
        var firstCommands = commands.Read();
        var firstSnapshot = await CaptureAsync(connection.ConnectionString, options);
        var firstPosting = recordingPosting.Results[0];
        Assert.Empty(initialFutureHireIds.Intersect(api.EarnedEmployeeIds));
        AssertEmployeeRowsUnchanged(before.Tables[nameof(VacationLedgerFinal)], firstSnapshot.Tables[nameof(VacationLedgerFinal)], inactiveLedgerRightsIds);
        AssertEmployeeRowsUnchanged(before.Tables[nameof(VacationMovement)], firstSnapshot.Tables[nameof(VacationMovement)], inactiveMovementIds);
        AssertEmployeeRowsUnchanged(before.Tables[nameof(VacationLedgerFinal)], firstSnapshot.Tables[nameof(VacationLedgerFinal)], BukBlockerReadCaptureTests.EmployeeIds);
        AssertEmployeeRowsUnchanged(before.Tables[nameof(VacationMovement)], firstSnapshot.Tables[nameof(VacationMovement)], BukBlockerReadCaptureTests.EmployeeIds);
        foreach (var key in before.Tables[nameof(VacationRequest)].ByKey.Keys)
            Assert.Contains(key, firstSnapshot.Tables[nameof(VacationRequest)].ByKey.Keys);

        commands.Reset();
        var secondTimer = System.Diagnostics.Stopwatch.StartNew();
        var second = await flowRunner.RunAsync(flowId, IntegrationTrigger.Manual);
        secondTimer.Stop();
        var secondCommands = commands.Read();
        var secondSnapshot = await CaptureAsync(connection.ConnectionString, options);
        var secondPosting = recordingPosting.Results[1];
        AssertEmployeeRowsUnchanged(before.Tables[nameof(VacationLedgerFinal)], secondSnapshot.Tables[nameof(VacationLedgerFinal)], inactiveLedgerRightsIds);
        AssertEmployeeRowsUnchanged(before.Tables[nameof(VacationMovement)], secondSnapshot.Tables[nameof(VacationMovement)], inactiveMovementIds);
        AssertEmployeeRowsUnchanged(before.Tables[nameof(VacationLedgerFinal)], secondSnapshot.Tables[nameof(VacationLedgerFinal)], BukBlockerReadCaptureTests.EmployeeIds);
        AssertEmployeeRowsUnchanged(before.Tables[nameof(VacationMovement)], secondSnapshot.Tables[nameof(VacationMovement)], BukBlockerReadCaptureTests.EmployeeIds);
        foreach (var key in before.Tables[nameof(VacationRequest)].ByKey.Keys)
            Assert.Contains(key, secondSnapshot.Tables[nameof(VacationRequest)].ByKey.Keys);

        Assert.Equal(first.Status, second.Status);
        Assert.NotEqual(IntegrationFlowRunStatus.Failed, first.Status);
        Assert.NotEqual(IntegrationFlowRunStatus.Failed, second.Status);
        Assert.Equal(first.FailedSteps, second.FailedSteps);
        Assert.Equal(0, firstSnapshot.DuplicateLedgerGroups);
        Assert.Equal(0, secondSnapshot.DuplicateLedgerGroups);
        Assert.Equal(0, firstSnapshot.DuplicateMovementPostingKeys);
        Assert.Equal(0, secondSnapshot.DuplicateMovementPostingKeys);
        var tableDiffs = new List<object>();
        foreach (var table in firstSnapshot.Tables.Keys)
        {
            Assert.Equal(firstSnapshot.Tables[table].Count, secondSnapshot.Tables[table].Count);
            var changedRows = firstSnapshot.Tables[table].ByKey.Keys.Union(secondSnapshot.Tables[table].ByKey.Keys, StringComparer.Ordinal)
                .Count(key => !firstSnapshot.Tables[table].ByKey.TryGetValue(key, out var firstHash)
                              || !secondSnapshot.Tables[table].ByKey.TryGetValue(key, out var secondHash)
                              || !string.Equals(firstHash, secondHash, StringComparison.Ordinal));
            if (changedRows > 0) tableDiffs.Add(new { Table = table, ChangedRows = changedRows });
        }
        Assert.True(tableDiffs.Count == 0,
            $"Non-idempotent tables: {JsonSerializer.Serialize(tableDiffs)}. Sanitized sync log summary: {JsonSerializer.Serialize(syncLogs.Summary())}");
        Assert.Equal(before.Tables[nameof(IndicatorSnapshot)].Hash, firstSnapshot.Tables[nameof(IndicatorSnapshot)].Hash);
        Assert.Equal(before.Tables[nameof(IndicatorSnapshot)].Hash, secondSnapshot.Tables[nameof(IndicatorSnapshot)].Hash);
        Assert.Equal(before.Tables[nameof(VacationMovement)].ByKey.Count, firstSnapshot.Tables[nameof(VacationMovement)].ByKey.Intersect(before.Tables[nameof(VacationMovement)].ByKey).Count());
        foreach (var row in before.Tables[nameof(VacationMovement)].ByKey)
            Assert.Equal(row.Value, firstSnapshot.Tables[nameof(VacationMovement)].ByKey[row.Key]);
        var newMovementKeys = firstSnapshot.Tables[nameof(VacationMovement)].ByKey.Keys
            .Except(before.Tables[nameof(VacationMovement)].ByKey.Keys).ToArray();
        var newMovementIds = newMovementKeys.Select(key => int.Parse(key.Split('|').Last(), CultureInfo.InvariantCulture)).ToHashSet();
        var newBukMovements = firstSnapshot.BukMovements.Values
            .Where(row => newMovementIds.Contains(row.MovementId)).ToArray();
        var postingReversals = newBukMovements.Where(row => row.SourceSystem == VacationMovementSource.Ibr
            && row.SourceRecordKey == "Corte20261214:ReatribucionGoce").ToArray();
        var newBukAdjustments = newBukMovements.Where(row => row.SourceRecordKey.StartsWith("BukTruncas:", StringComparison.Ordinal)).ToArray();
        var newOnboardingMovements = newBukMovements.Where(row => row.SourceRecordKey.StartsWith("BukOnboarding:", StringComparison.Ordinal)).ToArray();
        var newPostingMovements = newBukMovements.Where(row => row.SourceRecordKey.StartsWith("BukRequest:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(newMovementKeys.Length, newBukMovements.Length);
        Assert.Equal(newBukMovements.Length, newBukAdjustments.Length + newOnboardingMovements.Length
            + newPostingMovements.Length + postingReversals.Length);
        Assert.All(newOnboardingMovements, row => Assert.True(api.HasOnboardingEvidence(row.EmployeeId, row.SourceRecordKey, row.Period, row.Days),
            "A new onboarding movement does not match an earned_vacations row in the frozen Buk capture."));
        Assert.All(newPostingMovements, row => Assert.True(api.HasPostingEvidence(row.EmployeeId, row.SourceRecordKey, row.Days,
                row.ReferenceId, row.ReversalOfMovementId),
            "A new posting movement does not match the frozen Buk request and its approved/reversal state."));
        Assert.All(postingReversals, row => Assert.True(api.HasPostingReversalEvidence(row.EmployeeId,
                row.PostingKey, row.ReferenceId, row.Days, row.ReversalOfMovementId),
            "A Corte reattribution movement does not match the Buk reversal and frozen request."));
        Assert.All(postingReversals, reversal => Assert.Contains(newPostingMovements,
            posted => posted.EmployeeId == reversal.EmployeeId && posted.ReferenceId == reversal.ReferenceId));
        foreach (var group in newBukAdjustments.GroupBy(row => TruncasKey(row.EmployeeId, row.VinculoLaboralId, row.Period)))
        {
            var firstRow = group.First();
            var expected = api.ExpectedTruncas(firstRow.EmployeeId, firstRow.Period);
            Assert.NotNull(expected);
            var recognizedBefore = before.RecognizedTruncas.GetValueOrDefault(group.Key);
            var expectedDelta = decimal.Round(expected!.Value - recognizedBefore, 4, MidpointRounding.AwayFromZero);
            Assert.Equal(expectedDelta, decimal.Round(group.Sum(row => row.Days), 4, MidpointRounding.AwayFromZero));
            foreach (var row in group)
                Assert.Equal(expected.Value, row.SourceRecordKeyExpected);
        }

        Assert.False(firstPosting.DryRun || secondPosting.DryRun);
        Assert.Equal(firstPosting.Evaluated, secondPosting.Evaluated);
        Assert.True(firstPosting.Posted > 0, "The production-mode posting did not exercise any approved request.");
        Assert.Equal(0, secondPosting.Posted);
        Assert.Equal(0, secondPosting.Reversed);

        Console.WriteLine("VACATION_CERTIFICATION=" + JsonSerializer.Serialize(new
        {
            Database = connection.InitialCatalog,
            Source = api.SourceDescription,
            EmployeesInFrozenFeed = api.ActiveEmployeeCount,
            EarnedResponses = api.EarnedCalls,
            FrozenHashesVerified = api.VerifiedFiles,
            BukSourcedMovementsAdded = newBukMovements.Length,
            BukTruncasAdjustmentsAdded = newBukAdjustments.Length,
            BukOnboardingMovementsAdded = newOnboardingMovements.Length,
            BukOnboardingDaysAdded = newOnboardingMovements.Sum(row => row.Days),
            SanitizedSyncWarningsAndErrors = syncLogs.Summary(),
            Initial = before.Summary,
            FirstRun = new { first.Status, first.FailedSteps, DurationSeconds = firstTimer.Elapsed.TotalSeconds, firstCommands, firstPosting.Evaluated, firstPosting.Posted, firstPosting.Reversed, firstPosting.Reserved, firstPosting.Review, firstPosting.Skipped, firstPosting.DryRun },
            SecondRun = new { second.Status, second.FailedSteps, DurationSeconds = secondTimer.Elapsed.TotalSeconds, secondCommands, secondPosting.Evaluated, secondPosting.Posted, secondPosting.Reversed, secondPosting.Reserved, secondPosting.Review, secondPosting.Skipped, secondPosting.DryRun },
            AfterFirst = firstSnapshot.Summary,
            Final = secondSnapshot.Summary,
        }));
        Assert.True(first.FinishedAt >= first.StartedAt);
        Assert.True(second.FinishedAt >= second.StartedAt);
    }

    private static bool IsLocal(string source) =>
        source.Equals("(local)", StringComparison.OrdinalIgnoreCase)
        || source.Equals(".", StringComparison.OrdinalIgnoreCase)
        || source.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || source.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || source.Contains("PEAR-ETR3000058", StringComparison.OrdinalIgnoreCase);

    private static async Task<int[]> ReadFutureHireIdsAsync(IDbContextFactory<IbrDbContext> factory, DateOnly today)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Employees.AsNoTracking()
            .Where(row => row.CompanyId == 2 && row.Status == "activo" && row.HireDate > today)
            .Select(row => row.EmployeeId).Order().ToArrayAsync();
    }

    private static async Task<int[]> ReadInactiveLedgerRightsIdsAsync(IDbContextFactory<IbrDbContext> factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Employees.AsNoTracking().Where(employee => employee.CompanyId == 2
                && employee.Status == "inactivo"
                && db.LedgerFinales.Any(row => row.EmployeeId == employee.EmployeeId && row.IsCurrent
                    && row.VinculoLaboralId != null && (row.PendingBalance != 0 || row.EarnedDays != 0)))
            .Select(employee => employee.EmployeeId).Order().ToArrayAsync();
    }

    private static async Task<int[]> ReadInactiveLinkedMovementIdsAsync(IDbContextFactory<IbrDbContext> factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Employees.AsNoTracking().Where(employee => employee.CompanyId == 2
                && employee.Status == "inactivo"
                && db.VacationMovements.Any(row => row.EmployeeId == employee.EmployeeId
                    && row.State == VacationMovementState.Vigente && row.VinculoLaboralId != null))
            .Select(employee => employee.EmployeeId).Order().ToArrayAsync();
    }

    private static void AssertEmployeeRowsUnchanged(
        TableFingerprint before, TableFingerprint after, IReadOnlyCollection<int> employeeIds)
    {
        bool IsTarget(string key) => int.TryParse(key.Split('|')[0], NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var employeeId) && employeeIds.Contains(employeeId);
        var initial = before.ByKey.Where(item => IsTarget(item.Key)).ToArray();
        var current = after.ByKey.Where(item => IsTarget(item.Key)).ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        Assert.Equal(initial.Length, current.Count);
        foreach (var row in initial)
        {
            Assert.True(current.TryGetValue(row.Key, out var hash), $"Historical row disappeared or changed identity: {row.Key}");
            Assert.Equal(row.Value, hash);
        }
    }

    private static async Task<DatabaseSnapshot> CaptureAsync(string connectionString, DbContextOptions<IbrDbContext> options)
    {
        await using var db = new IbrDbContext(options);
        var types = new[]
        {
            typeof(VacationLedgerFinal), typeof(VacationMovement), typeof(VacationApiBuk),
            typeof(VacationRequest), typeof(VacationRequestAssignment), typeof(VacationPlan),
            typeof(VacationClosure), typeof(VacationConsolidationTracking),
            typeof(VacationConsolidationEvidence), typeof(IndicatorSnapshot),
            typeof(IndicatorSnapshotNeedDetail),
        };
        var tables = new Dictionary<string, TableFingerprint>(StringComparer.Ordinal);
        foreach (var type in types)
            tables.Add(type.Name, await FingerprintSqlAsync(db, type));

        var movementEvidence = await ReadMovementEvidenceAsync(connectionString);
        var movementStates = await db.VacationMovements.AsNoTracking()
            .GroupBy(row => row.State).Select(group => new { State = group.Key, Count = group.Count() }).ToListAsync();
        var duplicateLedgerGroups = await db.LedgerFinales.AsNoTracking().Where(row => row.IsCurrent)
            .GroupBy(row => new { row.EmployeeId, row.Period, row.BagType }).CountAsync(group => group.Count() > 1);
        var duplicatePostingKeys = await db.VacationMovements.AsNoTracking()
            .Where(row => row.State == VacationMovementState.Vigente && row.PostingKey != null)
            .GroupBy(row => row.PostingKey).CountAsync(group => group.Count() > 1);
        var summary = new
        {
            LedgerRows = await db.LedgerFinales.LongCountAsync(),
            LedgerEmployees = await db.LedgerFinales.Select(row => row.EmployeeId).Distinct().LongCountAsync(),
            LedgerBalance = await db.LedgerFinales.Select(row => (decimal?)row.PendingBalance).SumAsync() ?? 0m,
            MovementRows = movementStates.Sum(row => row.Count),
            MovementStates = movementStates.ToDictionary(row => row.State, row => row.Count),
            RequestRows = await db.VacationRequests.CountAsync(),
            AssignmentRows = await db.VacationRequestAssignments.CountAsync(),
            PlanRows = await db.VacationPlans.CountAsync(),
            ClosureRows = await db.VacationClosures.CountAsync(),
            EvidenceRows = await db.VacationConsolidationEvidences.CountAsync(),
            TrackingRows = await db.VacationConsolidationTrackings.CountAsync(),
            SnapshotRows = await db.IndicatorSnapshots.CountAsync(),
            duplicateLedgerGroups,
            duplicatePostingKeys,
        };
        return new DatabaseSnapshot(tables, summary, duplicateLedgerGroups, duplicatePostingKeys,
            movementEvidence.BukMovements, movementEvidence.RecognizedTruncas);
    }

    private static async Task<(IReadOnlyDictionary<int, BukSourcedMovement> BukMovements,
        IReadOnlyDictionary<string, decimal> RecognizedTruncas)> ReadMovementEvidenceAsync(string connectionString)
    {
        const string sql = """
            SELECT MovimientoID,EmployeeID,VinculoLaboralId,EarningPeriodId,Periodo,Dias,TipoMovimiento,Bolsa,ReferenciaTipo,ReferenciaID,SourceRecordKey,PostingKey,Estado,SourceSystem,ReversalOfMovementId
            FROM dbo.Vacaciones_Movimientos;
            """;
        var bukMovements = new Dictionary<int, BukSourcedMovement>();
        var recognized = new Dictionary<string, decimal>(StringComparer.Ordinal);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var movementId = reader.GetInt32(0);
            var employeeId = reader.GetInt32(1);
            var vinculo = reader.IsDBNull(2) ? null : reader.GetString(2);
            var earningPeriod = reader.IsDBNull(3) ? null : reader.GetString(3);
            var period = reader.IsDBNull(4) ? null : reader.GetString(4);
            var days = reader.GetDecimal(5);
            var type = reader.GetString(6);
            var bag = reader.IsDBNull(7) ? null : reader.GetString(7);
            var reference = reader.IsDBNull(8) ? null : reader.GetString(8);
            int? referenceId = reader.IsDBNull(9) ? null : reader.GetInt32(9);
            var sourceKey = reader.IsDBNull(10) ? null : reader.GetString(10);
            var postingKey = reader.IsDBNull(11) ? null : reader.GetString(11);
            var state = reader.GetString(12);
            var sourceSystem = reader.IsDBNull(13) ? null : reader.GetString(13);
            int? reversalOfMovementId = reader.IsDBNull(14) ? null : reader.GetInt32(14);
            var movement = new VacationMovement
            {
                EmployeeId = employeeId,
                VinculoLaboralId = vinculo,
                EarningPeriodId = earningPeriod,
                Period = period,
                Days = days,
                Type = type,
                Bag = bag,
                ReferenceType = reference,
                SourceRecordKey = sourceKey,
                State = state,
            };
            if (string.Equals(sourceSystem, VacationMovementSource.Buk, StringComparison.Ordinal)
                && sourceKey is not null
                && (sourceKey.StartsWith("BukTruncas:", StringComparison.Ordinal)
                    || sourceKey.StartsWith("BukOnboarding:", StringComparison.Ordinal)
                    || sourceKey.StartsWith("BukRequest:", StringComparison.Ordinal))
                || string.Equals(sourceSystem, VacationMovementSource.Ibr, StringComparison.Ordinal)
                    && sourceKey == "Corte20261214:ReatribucionGoce"
                    && postingKey?.StartsWith("BukReversal:", StringComparison.Ordinal) == true)
            {
                var expected = 0m;
                if (sourceKey?.StartsWith("BukTruncas:", StringComparison.Ordinal) == true)
                {
                    var segments = sourceKey.Split(':');
                    if (segments.Length == 3 && decimal.TryParse(segments[2], NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
                        expected = parsed;
                }
                bukMovements.Add(movementId, new BukSourcedMovement(movementId, employeeId, vinculo,
                    period ?? earningPeriod ?? string.Empty, days, sourceKey!, expected, referenceId,
                    reversalOfMovementId, sourceSystem!, postingKey));
            }
            if (!VacationTruncasRecognition.IsRecognizedTrunca(movement)) continue;
            foreach (var recognizedPeriod in new[] { period, earningPeriod }.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal))
            {
                var key = TruncasKey(employeeId, vinculo, recognizedPeriod);
                recognized[key] = recognized.GetValueOrDefault(key) + days;
            }
        }
        return (bukMovements, recognized);
    }

    private static string TruncasKey(int employeeId, string? vinculo, string? period) =>
        $"{employeeId}|{vinculo ?? "<NULL>"}|{period ?? "<NULL>"}";

    private static async Task<TableFingerprint> FingerprintSqlAsync(IbrDbContext db, Type clrType)
    {
        var entity = db.Model.FindEntityType(clrType) ?? throw new InvalidOperationException($"No EF mapping for {clrType.Name}.");
        var table = entity.GetTableName() ?? throw new InvalidOperationException($"No table mapping for {clrType.Name}.");
        var schema = entity.GetSchema();
        var store = StoreObjectIdentifier.Table(table, schema);
        var keyPropertyNames = clrType == typeof(VacationLedgerFinal)
            ? new[] { nameof(VacationLedgerFinal.EmployeeId), nameof(VacationLedgerFinal.VinculoLaboralId), nameof(VacationLedgerFinal.EarningPeriodId), nameof(VacationLedgerFinal.Id) }
            : clrType == typeof(VacationMovement)
                ? new[] { nameof(VacationMovement.EmployeeId), nameof(VacationMovement.VinculoLaboralId), nameof(VacationMovement.EarningPeriodId), nameof(VacationMovement.Id) }
                : clrType == typeof(VacationApiBuk)
                    ? new[] { nameof(VacationApiBuk.EmployeeId), nameof(VacationApiBuk.PeriodStartDate), nameof(VacationApiBuk.VacationDefinitionId), nameof(VacationApiBuk.Id) }
                    : clrType == typeof(VacationRequest)
                        ? new[] { nameof(VacationRequest.EmployeeId), nameof(VacationRequest.VacationId) }
                        : clrType == typeof(VacationRequestAssignment)
                            ? new[] { nameof(VacationRequestAssignment.VacationId), nameof(VacationRequestAssignment.MovementId), nameof(VacationRequestAssignment.Bag), nameof(VacationRequestAssignment.Period), nameof(VacationRequestAssignment.Id) }
                            : clrType == typeof(VacationPlan)
                                ? new[] { nameof(VacationPlan.EmployeeId), nameof(VacationPlan.SolicitudId), nameof(VacationPlan.ConnectId), nameof(VacationPlan.Id) }
                                : clrType == typeof(VacationClosure)
                                    ? new[] { nameof(VacationClosure.EmployeeId), nameof(VacationClosure.VinculoLaboralId), nameof(VacationClosure.EarningPeriodId), nameof(VacationClosure.Id) }
                                    : clrType == typeof(VacationConsolidationTracking)
                                        ? new[] { nameof(VacationConsolidationTracking.EmployeeId), nameof(VacationConsolidationTracking.VinculoLaboralId), nameof(VacationConsolidationTracking.EarningPeriodId), nameof(VacationConsolidationTracking.Id) }
                                        : clrType == typeof(VacationConsolidationEvidence)
                                            ? new[] { nameof(VacationConsolidationEvidence.EmployeeId), nameof(VacationConsolidationEvidence.VinculoLaboralId), nameof(VacationConsolidationEvidence.EarningPeriodId), nameof(VacationConsolidationEvidence.Id) }
                                            : clrType == typeof(IndicatorSnapshot)
                                                ? new[] { nameof(IndicatorSnapshot.Anio), nameof(IndicatorSnapshot.Mes), nameof(IndicatorSnapshot.CicloHito), nameof(IndicatorSnapshot.VersionCalculo), nameof(IndicatorSnapshot.CapturaVersion), nameof(IndicatorSnapshot.EmployeeId), nameof(IndicatorSnapshot.SnapshotId) }
                                                : clrType == typeof(IndicatorSnapshotNeedDetail)
                                                    ? new[] { nameof(IndicatorSnapshotNeedDetail.SnapshotId), nameof(IndicatorSnapshotNeedDetail.LedgerId), nameof(IndicatorSnapshotNeedDetail.Clasificacion), nameof(IndicatorSnapshotNeedDetail.DetailId) }
                                                    : throw new InvalidOperationException($"No certification key for {clrType.Name}.");
        var keys = keyPropertyNames.Select(name => entity.FindProperty(name)?.GetColumnName(store)
                ?? throw new InvalidOperationException($"Missing key mapping {clrType.Name}.{name}."))
            .ToArray();
        if (keys.Length == 0) throw new InvalidOperationException($"No primary key for {schema}.{table}.");
        var quote = static (string identifier) => $"[{identifier.Replace("]", "]]", StringComparison.Ordinal)}]";
        var sql = $"SELECT * FROM {quote(schema ?? "dbo")}.{quote(table)};";
        var rows = new SortedDictionary<string, string>(StringComparer.Ordinal);
        using var tableHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var connection = new SqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 180;
        Console.WriteLine($"VACATION_CERT_FINGERPRINT_START={clrType.Name}");
        await using var reader = await command.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess);
        var keyOrdinals = keys.Select(reader.GetOrdinal).ToArray();
        var rowCount = 0;
        while (await reader.ReadAsync())
        {
            var values = new string[reader.FieldCount];
            for (var ordinal = 0; ordinal < reader.FieldCount; ordinal++)
                values[ordinal] = Canonical(reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal));
            var key = string.Join("|", keyOrdinals.Select(ordinal => values[ordinal]));
            var rowHash = Hash(string.Join("\u001f", values));
            Assert.True(rows.TryAdd(key, rowHash), $"Duplicate primary key while fingerprinting {schema}.{table}: {key}");
            rowCount++;
        }
        foreach (var rowHash in rows.Values)
            tableHash.AppendData(Encoding.UTF8.GetBytes(rowHash + "\n"));
        return new TableFingerprint(rowCount, Convert.ToHexString(tableHash.GetHashAndReset()), rows);
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Canonical(object? value) => value switch
    {
        null => "<NULL>",
        byte[] bytes => Convert.ToBase64String(bytes),
        DateTime dateTime => dateTime.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("O", CultureInfo.InvariantCulture),
        Guid guid => guid.ToString("D"),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
        _ => value.ToString() ?? string.Empty,
    };

    private sealed record DatabaseSnapshot(IReadOnlyDictionary<string, TableFingerprint> Tables, object Summary,
        int DuplicateLedgerGroups, int DuplicateMovementPostingKeys,
        IReadOnlyDictionary<int, BukSourcedMovement> BukMovements,
        IReadOnlyDictionary<string, decimal> RecognizedTruncas);
    private sealed record TableFingerprint(int Count, string Hash, IReadOnlyDictionary<string, string> ByKey);
    private sealed record BukSourcedMovement(int MovementId, int EmployeeId, string? VinculoLaboralId,
        string Period, decimal Days, string SourceRecordKey, decimal SourceRecordKeyExpected,
        int? ReferenceId, int? ReversalOfMovementId, string SourceSystem, string? PostingKey);

    private sealed class SnapshotEmployeeJob(int employees) : IIntegrationJob
    {
        public string Provider => IntegrationProvider.Buk;
        public string Code => BukEmployeesJob.JobCode;
        public Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new IntegrationJobResult(Fetched: employees, Unchanged: employees,
                Notes: "Fixture local congelado; no se invocó Buk."));
    }

    private sealed class FrozenBukApiClient : IBukApiClient
    {
        private readonly IReadOnlyDictionary<int, IReadOnlyList<BukEarnedVacation>> earned;
        private readonly IReadOnlyDictionary<int, int> earnedStatuses;
        private readonly IReadOnlyDictionary<int, BukVacationsAvailable> balances;
        private readonly IReadOnlyDictionary<int, int> balanceStatuses;
        private readonly IReadOnlySet<int> unavailableBalances;
        private readonly IReadOnlyList<BukVacationRequest> requests;
        private readonly IReadOnlyDictionary<int, BukVacationRequest> requestsById;
        private readonly IReadOnlyDictionary<string, decimal> expectedTruncas;
        private int earnedCalls;

        private FrozenBukApiClient(IReadOnlyDictionary<int, IReadOnlyList<BukEarnedVacation>> earned,
            IReadOnlyDictionary<int, int> earnedStatuses,
            IReadOnlyDictionary<int, BukVacationsAvailable> balances,
            IReadOnlyDictionary<int, int> balanceStatuses,
            IReadOnlySet<int> unavailableBalances,
            IReadOnlyList<BukVacationRequest> requests, IReadOnlyDictionary<string, decimal> expectedTruncas,
            int activeEmployeeCount)
        {
            this.earned = earned;
            this.earnedStatuses = earnedStatuses;
            this.balances = balances;
            this.balanceStatuses = balanceStatuses;
            this.unavailableBalances = unavailableBalances;
            this.requests = requests;
            this.expectedTruncas = expectedTruncas;
            requestsById = requests.ToDictionary(row => row.Id);
            ActiveEmployeeCount = activeEmployeeCount;
        }

        public int ActiveEmployeeCount { get; }
        public int EarnedCalls => Volatile.Read(ref earnedCalls);
        public int VerifiedEmployeeFiles { get; private set; }
        public string SourceDescription => "Buk production GET capture 2026-12-14; manifest and all employee SHA-256 verified; no API calls";
        public decimal? ExpectedTruncas(int employeeId, string period) =>
            expectedTruncas.TryGetValue($"{employeeId}|{period}", out var value) ? value : null;
        public bool HasOnboardingEvidence(int employeeId, string sourceRecordKey, string period, decimal days)
        {
            var fields = sourceRecordKey.Split(':');
            if (fields.Length != 5
                || !int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var definitionId)
                || !DateOnly.TryParse(fields[2], CultureInfo.InvariantCulture, out var start)
                || !bool.TryParse(fields[3], out var proportional)
                || !bool.TryParse(fields[4], out var compensated)
                || !string.Equals(period, $"{start.Year}-{start.Year + 1}", StringComparison.Ordinal))
                return false;
            return earned.TryGetValue(employeeId, out var rows) && rows.Any(row =>
                row.VacationDefinitionId == definitionId
                && DateOnly.TryParse(row.PeriodStartDate, CultureInfo.InvariantCulture, out var rowStart)
                && rowStart == start
                && row.Proportional == proportional
                && (row.Compensated == true) == compensated
                && row.EarnedDays == days);
        }

        public static async Task<FrozenBukApiClient> LoadAsync(IDbContextFactory<IbrDbContext> factory, CancellationToken cancellationToken)
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "iBr", "Ekos", "certification", "buk-read-20261214");
            var manifestPath = Path.Combine(root, "manifest.json");
            var manifestBytes = await File.ReadAllBytesAsync(manifestPath, cancellationToken);
            Assert.Equal("C603FE946289F4E6E329DB15C85CF4403D7E5B1CE14BBE9082B490CE8B68B9D0",
                Convert.ToHexString(SHA256.HashData(manifestBytes)));
            var manifest = JsonSerializer.Deserialize<FrozenCaptureManifest>(manifestBytes,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException("Invalid frozen Buk manifest.");
            Assert.Equal(890, manifest.TargetEmployees);
            Assert.Equal(890, manifest.CapturedEmployees);
            Assert.Equal(0, manifest.FailedEmployees);
            Assert.Equal(2_608, manifest.EarnedRows);
            Assert.Equal(887, manifest.ProportionalRows);
            Assert.Equal(10_678.98m, manifest.ProportionalDays);
            Assert.Equal(890, manifest.EmployeeFileSha256.Count);

            var earned = new Dictionary<int, IReadOnlyList<BukEarnedVacation>>();
            var earnedStatuses = new Dictionary<int, int>();
            var balances = new Dictionary<int, BukVacationsAvailable>();
            var balanceStatuses = new Dictionary<int, int>();
            var unavailable = new HashSet<int>();
            var verified = 0;
            var json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            foreach (var (fileName, expectedHash) in manifest.EmployeeFileSha256.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                Assert.Equal(Path.GetFileName(fileName), fileName);
                var path = Path.Combine(root, "employees", fileName);
                var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
                Assert.Equal(expectedHash, Convert.ToHexString(SHA256.HashData(bytes)));
                using var envelope = JsonDocument.Parse(bytes);
                var employeeId = envelope.RootElement.GetProperty("employeeId").GetInt32();
                Assert.Equal($"{employeeId}.json", fileName);
                var earnedStatus = envelope.RootElement.GetProperty("earnedStatus").GetInt32();
                earnedStatuses.Add(employeeId, earnedStatus);
                if (earnedStatus == (int)HttpStatusCode.OK)
                {
                    var pages = envelope.RootElement.GetProperty("earnedPages").EnumerateArray();
                    var employeeEarned = new List<BukEarnedVacation>();
                    foreach (var page in pages)
                    {
                        using var pageDocument = JsonDocument.Parse(page.GetString() ?? throw new InvalidDataException($"Invalid earned page for employee {employeeId}."));
                        var data = pageDocument.RootElement.GetProperty("data").Deserialize<List<BukEarnedVacation>>(json) ?? [];
                        employeeEarned.AddRange(data);
                    }
                    earned.Add(employeeId, employeeEarned);
                }

                var balanceStatus = envelope.RootElement.GetProperty("balanceStatus").GetInt32();
                balanceStatuses.Add(employeeId, balanceStatus);
                if (balanceStatus == (int)HttpStatusCode.NotFound)
                {
                    unavailable.Add(employeeId);
                }
                else if (balanceStatus == (int)HttpStatusCode.OK)
                {
                    var body = envelope.RootElement.GetProperty("balanceBody").GetString()
                        ?? throw new InvalidDataException($"Missing balance body for employee {employeeId}.");
                    balances.Add(employeeId, JsonSerializer.Deserialize<BukVacationsAvailable>(body, json)
                        ?? throw new InvalidDataException($"Invalid balance response for employee {employeeId}."));
                }
                verified++;
            }

            var requestedPath = Path.Combine(root, "requested-vacations.json");
            var requestedBytes = await File.ReadAllBytesAsync(requestedPath, cancellationToken);
            Assert.Equal("81EF13FD0EFE1AF7906631D5E66D34F8F6D47056C45D22053F5F868D7502C458",
                Convert.ToHexString(SHA256.HashData(requestedBytes)));
            using var requested = JsonDocument.Parse(requestedBytes);
            Assert.Equal(200, requested.RootElement.GetProperty("status").GetInt32());
            var bukRequests = new List<BukVacationRequest>();
            foreach (var page in requested.RootElement.GetProperty("pages").EnumerateArray())
            {
                using var pageDocument = JsonDocument.Parse(page.GetString() ?? throw new InvalidDataException("Invalid requested vacations page."));
                bukRequests.AddRange(pageDocument.RootElement.GetProperty("data").Deserialize<List<BukVacationRequest>>(json) ?? []);
            }

            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            var hireDates = await db.Employees.AsNoTracking().Where(row => row.CompanyId == 2)
                .Select(row => new { row.EmployeeId, row.HireDate })
                .ToDictionaryAsync(row => row.EmployeeId, row => row.HireDate, cancellationToken);
            var expectedTruncas = new Dictionary<string, decimal>(StringComparer.Ordinal);
            foreach (var (employeeId, rows) in earned)
            {
                if (!hireDates.TryGetValue(employeeId, out var hireDate) || hireDate is null) continue;
                foreach (var grouping in rows.Where(row => row.Proportional == true
                                                           && DateOnly.TryParse(row.PeriodStartDate, out var start)
                                                           && start >= hireDate.Value
                                                           && start <= new DateOnly(2026, 12, 14))
                                                .GroupBy(row => DateOnly.Parse(row.PeriodStartDate!, CultureInfo.InvariantCulture).Year))
                {
                    var label = $"{grouping.Key}-{grouping.Key + 1}";
                    expectedTruncas[$"{employeeId}|{label}"] = decimal.Round(
                        grouping.Sum(row => row.EarnedDays), 4, MidpointRounding.AwayFromZero);
                }
            }
            var activeEmployees = await db.Employees.AsNoTracking()
                .CountAsync(row => row.CompanyId == 2 && row.Status == "activo", cancellationToken);
            var api = new FrozenBukApiClient(
                earned, earnedStatuses, balances, balanceStatuses, unavailable,
                bukRequests, expectedTruncas, activeEmployees)
            {
                VerifiedEmployeeFiles = verified,
            };
            return api;
        }

        public Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukArea>>([]);
        public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukCargo>>([]);
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukEmployee>>([]);
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(int connectionId, string path, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukEmployee>>([]);
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(int connectionId, string documentNumber, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukEmployee>>([]);
        public Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromException<BukEmployee?>(NotCaptured("employees/{id}", employeeId));
        public Task<BukEmployeeLookup> LookupEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult(new BukEmployeeLookup(BukEmployeeLookupStatus.Error,
                Error: NotCaptured("employees/{id}", employeeId).Message));
        public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref earnedCalls);
            try
            {
                return Task.FromResult(ResolveCapturedEarned(employeeId, earnedStatuses, earned));
            }
            catch (Exception exception)
            {
                return Task.FromException<IReadOnlyList<BukEarnedVacation>>(exception);
            }
        }
        public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(int connectionId, BukVacationRequestFilter? filter, CancellationToken cancellationToken)
        {
            IReadOnlyList<BukVacationRequest> result = string.Equals(filter?.Status, "approved", StringComparison.OrdinalIgnoreCase)
                ? requests.Where(row => row.Status == "approved").ToArray()
                : requests;
            return Task.FromResult(result);
        }
        public Task<BukVacationRequest?> GetRequestedVacationAsync(int connectionId, int vacationId, CancellationToken cancellationToken) =>
            Task.FromResult(requestsById.TryGetValue(vacationId, out var row) ? row : null);
        public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukCompany>>([]);
        public Task<BukVacationsAvailable?> GetAvailableVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken)
        {
            try
            {
                return Task.FromResult(ResolveCapturedBalance(employeeId, balanceStatuses, balances, unavailableBalances));
            }
            catch (Exception exception)
            {
                return Task.FromException<BukVacationsAvailable?>(exception);
            }
        }
        public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukVacationDefinition>>([]);

    }

    private static IReadOnlyList<BukEarnedVacation> ResolveCapturedEarned(
        int employeeId,
        IReadOnlyDictionary<int, int> statuses,
        IReadOnlyDictionary<int, IReadOnlyList<BukEarnedVacation>> rows)
    {
        if (!statuses.TryGetValue(employeeId, out var status))
            throw NotCaptured("earned_vacations", employeeId);
        if (status != (int)HttpStatusCode.OK)
            throw HttpFailure("earned_vacations", employeeId, status);
        return rows.TryGetValue(employeeId, out var capturedRows)
            ? capturedRows
            : throw new InvalidDataException($"earned_vacations HTTP 200 carece de cuerpo capturado para EmployeeID {employeeId}.");
    }

    private static BukVacationsAvailable? ResolveCapturedBalance(
        int employeeId,
        IReadOnlyDictionary<int, int> statuses,
        IReadOnlyDictionary<int, BukVacationsAvailable> balances,
        IReadOnlySet<int> unavailable)
    {
        if (!statuses.TryGetValue(employeeId, out var status))
            throw NotCaptured("vacations_available", employeeId);
        if (status == (int)HttpStatusCode.NotFound && unavailable.Contains(employeeId)) return null;
        if (status != (int)HttpStatusCode.OK)
            throw HttpFailure("vacations_available", employeeId, status);
        return balances.TryGetValue(employeeId, out var capturedBalance)
            ? capturedBalance
            : throw new InvalidDataException($"vacations_available HTTP 200 carece de cuerpo capturado para EmployeeID {employeeId}.");
    }

    private static InvalidDataException NotCaptured(string endpoint, int employeeId) =>
        new($"La captura Buk no contiene respuesta para {endpoint}, EmployeeID {employeeId}; no se simula un feed vacío.");

    private static HttpRequestException HttpFailure(string endpoint, int employeeId, int status) =>
        new($"La captura Buk registra HTTP {status} para {endpoint}, EmployeeID {employeeId}.",
            inner: null, statusCode: (HttpStatusCode)status);

    private sealed class FrozenCaptureManifest
    {
        public int TargetEmployees { get; init; }
        public int CapturedEmployees { get; init; }
        public int FailedEmployees { get; init; }
        public int EarnedRows { get; init; }
        public int ProportionalRows { get; init; }
        public decimal ProportionalDays { get; init; }
        public Dictionary<string, string> EmployeeFileSha256 { get; init; } = new(StringComparer.Ordinal);
    }

    private sealed class SanitizedLogSink
    {
        private readonly ConcurrentBag<(LogLevel Level, string Exception, string Message)> entries = [];
        public void Add(LogLevel level, Exception? exception, string message) => entries.Add((
            level,
            exception?.GetBaseException().GetType().Name ?? "none",
            Regex.Replace(exception?.GetBaseException().Message ?? message, @"\b\d+\b", "<n>")));
        public object Summary() => entries.GroupBy(item => new { item.Level, item.Exception, item.Message })
            .Select(group => new { group.Key.Level, group.Key.Exception, group.Key.Message, Count = group.Count() })
            .OrderByDescending(item => item.Count).ToArray();
    }

    private sealed class SanitizedTestLogger<T>(SanitizedLogSink sink) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) sink.Add(logLevel, exception, formatter(state, exception));
        }
        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class RecordingPostingService(IVacationBukLedgerPostingService inner) : IVacationBukLedgerPostingService
    {
        public List<VacationBukPostingResult> Results { get; } = [];
        public async Task<VacationBukPostingResult> ProcessAsync(int? employeeId = null, CancellationToken cancellationToken = default)
        {
            var result = await inner.ProcessAsync(employeeId, cancellationToken);
            Results.Add(result);
            return result;
        }
    }

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(new IbrDbContext(options));
    }

    private sealed class SqlCommandCounter : DbCommandInterceptor
    {
        private long total, reads, writes, other;
        public void Reset() { Interlocked.Exchange(ref total, 0); Interlocked.Exchange(ref reads, 0); Interlocked.Exchange(ref writes, 0); Interlocked.Exchange(ref other, 0); }
        public object Read() => new { Total = Interlocked.Read(ref total), Reads = Interlocked.Read(ref reads), Writes = Interlocked.Read(ref writes), Other = Interlocked.Read(ref other) };
        private void Count(DbCommand command)
        {
            Interlocked.Increment(ref total);
            var sql = command.CommandText.TrimStart();
            if (sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("WITH", StringComparison.OrdinalIgnoreCase)) Interlocked.Increment(ref reads);
            else if (sql.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase)) Interlocked.Increment(ref writes);
            else Interlocked.Increment(ref other);
        }
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) { Count(command); return result; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) { Count(command); return ValueTask.FromResult(result); }
        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result) { Count(command); return result; }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) { Count(command); return ValueTask.FromResult(result); }
        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result) { Count(command); return result; }
        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default) { Count(command); return ValueTask.FromResult(result); }
    }
}

public sealed class LocalVacationCopyFactAttribute : FactAttribute
{
    public LocalVacationCopyFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("IBR_VACATION_CERT_CONNECTION")))
            Skip = "Requires IBR_VACATION_CERT_CONNECTION pointing to a disposable local full-data clone.";
    }
}
