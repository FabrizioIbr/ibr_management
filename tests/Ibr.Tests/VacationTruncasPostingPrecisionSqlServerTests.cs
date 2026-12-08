using System.Globalization;
using System.Runtime.ExceptionServices;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace Ibr.Tests;

[Collection("SqlServerIntegration")]
public sealed class VacationTruncasPostingPrecisionSqlServerTests
{
    private const int EmployeeId = 9901;
    private const string Period = "2026-2027";
    private const string Vinculo = "BUK:9901:2026-08-01";
    private static readonly DateOnly HireDate = new(2026, 8, 1);
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 17, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    public async Task Truncas_reconocen_delta_de_precision_y_conservan_postingkeys_historicas()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_truncas_precision_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var test = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        Exception? testFailure = null;

        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(test.ConnectionString)
                .Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);
            var movementService = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
            var originalKey = "BukTruncas:9901:BUK:9901:2026-08-01:2026-2027:29.58:2026-12-06";
            var historicalFixtures = new Dictionary<string, (int EmployeeId, decimal Days)>
            {
                ["BukTruncas:26109:BUK:26109:2026-12-02:2026-2027:0.42:2026-12-06"] = (26109, 0.42m),
                ["BukTruncas:26044:BUK:26044:2026-12-01:2026-2027:0.5:2026-12-06"] = (26044, 0.5m),
                ["BukTruncas:25814:BUK:25814:2026-11-25:2026-2027:1:2026-12-06"] = (25814, 1m),
            };

            await using (var db = new IbrDbContext(options))
            {
                await CreateMinimalSchemaAsync(db);
                db.Employees.Add(new Employee
                {
                    EmployeeId = EmployeeId,
                    CompanyId = 2,
                    FullName = "Truncas precision SQL test",
                    Email = "truncas.precision@example.test",
                    DocumentType = "DNI",
                    DocumentNumber = "99010001",
                    HireDate = HireDate,
                    Status = "activo",
                });

                db.VacationMovements.Add(HistoricalTrunca(
                    EmployeeId, 29.58m, originalKey, "BukTruncas:2026-2027:29.58"));
                foreach (var (key, fixture) in historicalFixtures)
                {
                    db.VacationMovements.Add(HistoricalTrunca(
                        fixture.EmployeeId, fixture.Days, key, key[(key.LastIndexOf(':') + 1)..]));
                }

                await db.SaveChangesAsync();
            }

            Assert.Equal("0.42", 0.42m.ToString("0.####", CultureInfo.InvariantCulture));
            Assert.Equal("0.5", 0.5m.ToString("0.####", CultureInfo.InvariantCulture));
            Assert.Equal("1", 1m.ToString("0.####", CultureInfo.InvariantCulture));
            Assert.Equal("29.58", 29.58m.ToString("0.####", CultureInfo.InvariantCulture));

            var evidence = Evidence(29.5833m);
            var first = await ApplyAsync(factory, movementService, evidence, new DateOnly(2026, 12, 6));
            Assert.True(first.Posted);
            Assert.Equal(0.0033m, first.Delta);

            var keyAfterPrecisionIncrease =
                "BukTruncas:9901:BUK:9901:2026-08-01:2026-2027:29.5833:2026-12-06";
            await using (var db = new IbrDbContext(options))
            {
                var movements = await db.VacationMovements
                    .Where(row => row.EmployeeId == EmployeeId && row.State == VacationMovementState.Vigente)
                    .ToListAsync();
                Assert.Contains(movements, row => row.PostingKey == originalKey && row.Days == 29.58m);
                Assert.Contains(movements, row => row.PostingKey == keyAfterPrecisionIncrease && row.Days == 0.0033m);
                Assert.Equal(2, movements.Count);

                var retainedKeys = await db.VacationMovements
                    .Where(row => historicalFixtures.Keys.Contains(row.PostingKey!))
                    .Select(row => row.PostingKey!)
                    .ToListAsync();
                Assert.Equal(historicalFixtures.Keys.Order(), retainedKeys.Order());
                Assert.Equal(5, await db.VacationMovements
                    .Where(row => row.PostingKey != null)
                    .Select(row => row.PostingKey)
                    .Distinct()
                    .CountAsync());
            }

            var sameDayReplay = await ApplyAsync(factory, movementService, evidence, new DateOnly(2026, 12, 6));
            Assert.False(sameDayReplay.Posted);
            var nextDayReplay = await ApplyAsync(factory, movementService, evidence, new DateOnly(2026, 12, 7));
            Assert.False(nextDayReplay.Posted);

            var lowerEvidence = await ApplyAsync(
                factory, movementService, Evidence(29.57m), new DateOnly(2026, 12, 7));
            Assert.True(lowerEvidence.Posted);
            Assert.Equal(-0.0133m, lowerEvidence.Delta);
            var lowerEvidenceReplay = await ApplyAsync(
                factory, movementService, Evidence(29.57m), new DateOnly(2026, 12, 7));
            Assert.False(lowerEvidenceReplay.Posted);

            var oneTenThousandth = await ApplyAsync(
                factory, movementService, Evidence(29.5699m), new DateOnly(2026, 12, 8));
            Assert.True(oneTenThousandth.Posted);
            Assert.Equal(-0.0001m, oneTenThousandth.Delta);
            var oneTenThousandthReplay = await ApplyAsync(
                factory, movementService, Evidence(29.5699m), new DateOnly(2026, 12, 8));
            Assert.False(oneTenThousandthReplay.Posted);

            await using (var db = new IbrDbContext(options))
            {
                var movements = await db.VacationMovements
                    .Where(row => row.EmployeeId == EmployeeId && row.State == VacationMovementState.Vigente)
                    .ToListAsync();
                Assert.Equal(4, movements.Count);
                Assert.Equal(29.5699m, movements.Sum(row => row.Days));
                Assert.Contains(movements, row => row.PostingKey == originalKey && row.Days == 29.58m);
                Assert.Contains(movements, row => row.PostingKey == keyAfterPrecisionIncrease && row.Days == 0.0033m);
                Assert.Contains(movements, row => row.PostingKey ==
                    "BukTruncas:9901:BUK:9901:2026-08-01:2026-2027:29.57:2026-12-07" && row.Days == -0.0133m);
                Assert.Contains(movements, row => row.PostingKey ==
                    "BukTruncas:9901:BUK:9901:2026-08-01:2026-2027:29.5699:2026-12-08" && row.Days == -0.0001m);
                Assert.Equal(movements.Count, movements.Select(row => row.PostingKey).Distinct().Count());

                var historicalKeysAfter = await db.VacationMovements
                    .Where(row => historicalFixtures.Keys.Contains(row.PostingKey!))
                    .Select(row => row.PostingKey!)
                    .ToListAsync();
                Assert.Equal(historicalFixtures.Keys.Order(), historicalKeysAfter.Order());
            }
        }
        catch (Exception exception)
        {
            testFailure = exception;
        }
        finally
        {
            try
            {
                await DropDatabaseAsync(master.ConnectionString, databaseName);
            }
            catch (Exception cleanupException)
            {
                if (testFailure is null)
                    throw;
                testFailure.Data["DatabaseCleanupException"] = cleanupException;
            }
        }

        if (testFailure is not null)
            ExceptionDispatchInfo.Capture(testFailure).Throw();
    }

    private static VacationMovement HistoricalTrunca(int employeeId, decimal days, string postingKey, string sourceRecordKey) =>
        new()
        {
            EmployeeId = employeeId,
            Type = VacationMovementType.Truncas,
            Bag = VacationMovementBag.Truncas,
            Period = Period,
            Date = new DateOnly(2026, 12, 6),
            Days = days,
            ReferenceType = VacationMovementReference.Manual,
            Reason = "Synthetic historical Buk truncas posting key",
            State = VacationMovementState.Vigente,
            CreatedBy = "SQL test",
            CreatedAt = Now.UtcDateTime,
            VinculoLaboralId = employeeId == EmployeeId ? Vinculo : $"BUK:{employeeId}:synthetic",
            EarningPeriodId = Period,
            PostingKey = postingKey,
            SourceSystem = VacationMovementSource.Buk,
            SourceRecordKey = sourceRecordKey,
        };

    private static IReadOnlyList<BukEarnedVacation> Evidence(decimal earnedDays) =>
    [
        new()
        {
            VacationDefinitionId = 8,
            PeriodStartDate = "2026-08-01",
            EarnedDays = earnedDays,
            Proportional = true,
        },
    ];

    private static async Task<VacationBukTruncasResult> ApplyAsync(
        IDbContextFactory<IbrDbContext> factory,
        VacationMovementService movementService,
        IReadOnlyList<BukEarnedVacation> evidence,
        DateOnly today)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await VacationBukTruncasPosting.ApplyAsync(db, movementService, EmployeeId, evidence, today);
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync();
    }

    private static async Task CreateMinimalSchemaAsync(IbrDbContext db)
    {
        var requiredTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Empleados",
            "EmpleadoPeriodos",
            "Vacaciones_LedgerFinal",
            "Vacaciones_Movimientos",
        };
        var script = db.Database.GenerateCreateScript();
        var batches = Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();

        foreach (var batch in batches)
        {
            var match = Regex.Match(
                batch,
                @"^\s*CREATE\s+TABLE\s+(?:\[dbo\]\.)?\[(?<name>[^\]]+)\]",
                RegexOptions.IgnoreCase);
            if (!match.Success || !requiredTables.Contains(match.Groups["name"].Value))
                continue;

            await using var command = connection.CreateCommand();
            command.CommandText = RemoveForeignKeys(batch);
            command.CommandTimeout = 120;
            await command.ExecuteNonQueryAsync();
        }
    }

    private static string RemoveForeignKeys(string batch) =>
        Regex.Replace(
            Regex.Replace(
                batch,
                @"^\s*CONSTRAINT\s+\[[^\]]+\]\s+FOREIGN\s+KEY\s+.*?,?\s*$",
                string.Empty,
                RegexOptions.Multiline | RegexOptions.IgnoreCase),
            @",(\s*)\)",
            "$1)",
            RegexOptions.Multiline);

    private static async Task DropDatabaseAsync(string masterConnection, string databaseName)
    {
        SqlConnection.ClearAllPools();
        var builder = new SqlConnectionStringBuilder(masterConnection) { Pooling = false };
        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 120;
        command.CommandText = $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END";
        await command.ExecuteNonQueryAsync();
    }
}
