using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Ibr.Application.Auth;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Xunit.Abstractions;

namespace Ibr.Tests;

[Collection("SqlServerIntegration")]
public sealed class VacationManagementPerformanceSqlServerTests(ITestOutputHelper output)
{
    private const int FirstEmployeeId = 980_000;
    private const int MaxEmployees = 3_500;
    private static readonly DateTimeOffset CapturedAt = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private static readonly int[] SampleSizes = [150, 843, 3_500];
    private const int Samples = 5;

    [SqlServerFact]
    public async Task Optimized_dashboard_y_expediente_por_tamano_en_sqlserver_aislado()
    {
        var reportPath = Path.Combine(Directory.GetCurrentDirectory(), "remuneraciones-performance-optimized.jsonl");
        File.Delete(reportPath);
        output.WriteLine($"optimizedReport={reportPath}");
        var source = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION"));
        var database = $"ibr_remuneraciones_perf_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}]; ALTER DATABASE [{database}] SET COMPATIBILITY_LEVEL = 160;");
        try
        {
            var metrics = new SqlMetricsInterceptor();
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(target.ConnectionString, sql => sql.CommandTimeout(120))
                .AddInterceptors(metrics)
                .Options;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                await CreateRemuneracionesSupportAsync(target.ConnectionString);
                setup.Companies.Add(new Company { CompanyId = 2, Name = "Remuneraciones performance", IsActive = true });
                for (var offset = 0; offset < MaxEmployees; offset++)
                {
                    var employeeId = FirstEmployeeId + offset;
                    setup.Employees.Add(new Employee
                    {
                        EmployeeId = employeeId, CompanyId = 2, FullName = $"Colaborador {employeeId}",
                        Email = $"employee-{employeeId}@ibr.test", DocumentType = "DNI",
                        DocumentNumber = employeeId.ToString(), HireDate = new DateOnly(2020, 1, 1),
                        Status = offset < SampleSizes[0] ? "activo" : "inactivo",
                        SaldoActualBuk = 24m, SaldosBukSyncAt = CapturedAt.UtcDateTime
                    });
                    setup.LedgerFinales.Add(new VacationLedgerFinal
                    {
                        EmployeeId = employeeId, Period = "2025-2026",
                        PeriodStartDate = new DateOnly(2025, 1, 1), PeriodEndDate = new DateOnly(2025, 12, 31),
                        MaxUseDate = new DateOnly(2026, 12, 31), BagType = VacationLedgerCategory.Legales,
                        EarnedDays = 30m, PendingBalance = 30m, IsCurrent = true,
                        VinculoLaboralId = $"BUK:{employeeId}:2020-01-01", EarningPeriodId = "2025-2026",
                        Confidence = "Alta", CalculatedAt = CapturedAt.UtcDateTime
                    });
                    setup.VacationMovements.Add(new VacationMovement
                    {
                        EmployeeId = employeeId, Type = VacationMovementType.Devengo,
                        Bag = VacationMovementBag.Legales, Period = "2025-2026", EarningPeriodId = "2025-2026",
                        VinculoLaboralId = $"BUK:{employeeId}:2020-01-01", Date = new DateOnly(2025, 1, 1),
                        Days = 30m, State = VacationMovementState.Vigente,
                        SourceSystem = VacationMovementSource.Historico,
                        SourceRecordKey = $"perf:earning:{employeeId}", PostingKey = null, CreatedBy = "benchmark",
                        CreatedAt = CapturedAt.UtcDateTime, Reason = "Carga sintética de rendimiento"
                    });
                    setup.PeriodosApiBuk.Add(new VacationApiBuk
                    {
                        EmployeeId = employeeId, PeriodStartDate = new DateOnly(2025, 1, 1), EarnedDays = 30m,
                        SyncedAt = CapturedAt.UtcDateTime
                    });
                }

                await setup.SaveChangesAsync();
            }

            var dashboardCache = new MemoryCache(new MemoryCacheOptions());
            var refreshSignal = new FunctionalCacheRefreshSignal(dashboardCache);
            var service = new VacationManagementService(new TestDbContextFactory(options),
                new FixedClock(CapturedAt), new AllowAllWriteGuard(), new AllowHistoricalWriteGuard(),
                refreshSignal, dashboardCache: dashboardCache);
            var hasBukDifference = false;

            foreach (var size in SampleSizes)
            {
                await SetEligibleCountAsync(target.ConnectionString, size);
                refreshSignal.NotifyRefreshed();
                var scenarios = new Dictionary<string, Func<int, Task<object?>>>
                {
                    ["dashboard-first"] = async _ => await service.GetDashboardAsync(new VacationManagementDashboardQuery()),
                    ["dashboard-repeat"] = async _ => await service.GetDashboardAsync(new VacationManagementDashboardQuery()),
                    ["dashboard-cold-concurrent"] = async _ =>
                    {
                        refreshSignal.NotifyRefreshed();
                        var results = await Task.WhenAll(Enumerable.Range(0, 8)
                            .Select(_ => service.GetDashboardAsync(new VacationManagementDashboardQuery())));
                        Assert.All(results, result => Assert.Equal(results[0].Total, result.Total));
                        return results[0];
                    },
                    ["page-change"] = async _ => await service.GetDashboardAsync(new VacationManagementDashboardQuery(Page: 2)),
                    ["category-change"] = async _ => await service.GetDashboardAsync(new VacationManagementDashboardQuery(Type: "Trazabilidad incompleta")),
                    ["search"] = async index => await service.GetDashboardAsync(new VacationManagementDashboardQuery(Search: (FirstEmployeeId + index).ToString())),
                    ["employee-case"] = async _ => await service.GetEmployeeCaseAsync(FirstEmployeeId),
                    ["post-change-refresh"] = async _ =>
                    {
                        refreshSignal.NotifyEmployeeChanged(FirstEmployeeId);
                        await service.GetDashboardAsync(new VacationManagementDashboardQuery());
                        await service.GetEmployeeCaseAsync(FirstEmployeeId);
                        return null;
                    },
                    ["post-buk-sync-refresh"] = async _ =>
                    {
                        refreshSignal.NotifyRefreshed();
                        return await service.GetDashboardAsync(new VacationManagementDashboardQuery());
                    }
                };

                foreach (var (scenario, operation) in scenarios)
                {
                    var latencies = new List<double>(Samples);
                    var perSampleCommands = new List<int>(Samples);
                    var beforeAllocated = GC.GetTotalAllocatedBytes(precise: true);
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    var retainedBefore = GC.GetTotalMemory(forceFullCollection: true);
                    metrics.Reset();
                    for (var sample = 0; sample < Samples; sample++)
                    {
                        if (scenario == "post-buk-sync-refresh" && sample == 0)
                        {
                            await UpdateBukEvidenceAsync(options, FirstEmployeeId, 31m);
                            metrics.Reset();
                            hasBukDifference = true;
                        }
                        if (scenario == "dashboard-first") refreshSignal.NotifyRefreshed();
                        metrics.BeginSample();
                        var timer = Stopwatch.StartNew();
                        var result = await operation(sample % 100);
                        timer.Stop();
                        latencies.Add(timer.Elapsed.TotalMilliseconds);
                        perSampleCommands.Add(metrics.EndSample());
                        if (result is VacationManagementDashboardDto dashboard)
                        {
                            var expected = scenario == "search" ? (hasBukDifference && sample == 0 ? 2 : 1)
                                : size + (hasBukDifference && scenario != "category-change" ? 1 : 0);
                            Assert.Equal(expected, dashboard.Total);
                            Assert.All(dashboard.Findings, row => Assert.True(row.EmployeeId >= FirstEmployeeId));
                        }
                    }
                    var allocated = GC.GetTotalAllocatedBytes(precise: true) - beforeAllocated;
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    var retainedAfter = GC.GetTotalMemory(forceFullCollection: true);
                    var record = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        phase = "optimized",
                        diagnosedEmployeesPerCall = scenario is "employee-case" ? 1 : scenario is "post-change-refresh" ? size + 1 : size,
                        officialReaderCallsPerCall = scenario is "post-change-refresh" ? 2 : 1,
                        size,
                        scenario,
                        samples = Samples,
                        p50Ms = Percentile(latencies, .50),
                        p95Ms = Percentile(latencies, .95),
                        sqlCommandsPerCall = perSampleCommands,
                        sqlCommandsTotal = metrics.CommandCount,
                        maxSqlParameters = metrics.MaxParameterCount,
                        openJsonCollectionQueries = metrics.OpenJsonCommands,
                        rowsBySource = metrics.RowCounts,
                        allocatedMB = Math.Round(allocated / 1024d / 1024d, 2),
                        retainedDeltaMB = Math.Round((retainedAfter - retainedBefore) / 1024d / 1024d, 2)
                    });
                    await File.AppendAllTextAsync(reportPath, record + Environment.NewLine);
                    output.WriteLine(record);
                }
            }
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    private static async Task CreateRemuneracionesSupportAsync(string connectionString)
    {
        await ExecuteAsync(connectionString, """
            CREATE TABLE dbo.Areas(AreaID int NOT NULL PRIMARY KEY, Name nvarchar(200) NOT NULL);
            CREATE TABLE dbo.Convenios_Acumulacion
            (
                Id int IDENTITY(1,1) NOT NULL PRIMARY KEY, EmployeeID int NOT NULL,
                MovimientoID int NULL, NumeroDocumentoLegal varchar(50) NULL,
                PeriodoAcumulado varchar(20) NOT NULL, DiasAcumulados decimal(12,4) NOT NULL,
                FechaDocumento date NULL, DocumentoSubidoBuk bit NOT NULL DEFAULT 0,
                DocumentoFirmado bit NOT NULL DEFAULT 0, Estado varchar(20) NOT NULL DEFAULT 'Activo',
                EsHistorico bit NOT NULL DEFAULT 0, EstadoContable varchar(30) NULL,
                SourceRecordKey nvarchar(200) NULL, VinculoLaboralId nvarchar(80) NULL,
                EarningPeriodId nvarchar(40) NULL, CreatedAt datetime2 NOT NULL DEFAULT sysutcdatetime()
            );
            CREATE TABLE dbo.Remuneraciones_Historico_Auditoria
            (
                Id int IDENTITY(1,1) NOT NULL PRIMARY KEY, Accion varchar(40) NOT NULL,
                Actor nvarchar(150) NOT NULL, Tipo varchar(20) NOT NULL,
                SourceRecordKey nvarchar(200) NOT NULL, EmployeeID int NOT NULL,
                Periodo nvarchar(20) NOT NULL, Dias decimal(10,2) NOT NULL, MovimientoID int NULL,
                Detalle nvarchar(2000) NULL, Fecha datetime2 NOT NULL
            );
            """);
    }

    private static Task SetEligibleCountAsync(string connectionString, int count) => ExecuteAsync(connectionString, $"""
        UPDATE dbo.Empleados SET Status = CASE WHEN EmployeeID < {FirstEmployeeId + count} THEN 'activo' ELSE 'inactivo' END
        WHERE EmployeeID >= {FirstEmployeeId} AND EmployeeID < {FirstEmployeeId + MaxEmployees};
        """);

    private static async Task UpdateBukEvidenceAsync(DbContextOptions<IbrDbContext> options, int employeeId, decimal earnedDays)
    {
        await using var db = new IbrDbContext(options);
        var evidence = await db.PeriodosApiBuk.SingleAsync(row => row.EmployeeId == employeeId);
        evidence.EarnedDays = earnedDays;
        await db.SaveChangesAsync();
    }

    private static double Percentile(IReadOnlyList<double> values, double percentile)
    {
        var ordered = values.Order().ToArray();
        return Math.Round(ordered[Math.Clamp((int)Math.Ceiling(percentile * ordered.Length) - 1, 0, ordered.Length - 1)], 2);
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 120;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class SqlMetricsInterceptor : DbCommandInterceptor
    {
        private int commandCount;
        private int sampleCommandCount;
        private int maxParameterCount;
        private int openJsonCommands;
        private bool inSample;
        private readonly ConcurrentDictionary<string, int> rowCounts = new(StringComparer.OrdinalIgnoreCase);
        public int CommandCount => Volatile.Read(ref commandCount);
        public int MaxParameterCount => Volatile.Read(ref maxParameterCount);
        public int OpenJsonCommands => Volatile.Read(ref openJsonCommands);
        public IReadOnlyDictionary<string, int> RowCounts => rowCounts;
        public void Reset()
        {
            Interlocked.Exchange(ref commandCount, 0);
            Interlocked.Exchange(ref sampleCommandCount, 0);
            Interlocked.Exchange(ref maxParameterCount, 0);
            Interlocked.Exchange(ref openJsonCommands, 0);
            rowCounts.Clear();
        }
        public void BeginSample() { Interlocked.Exchange(ref sampleCommandCount, 0); inSample = true; }
        public int EndSample() { inSample = false; return Volatile.Read(ref sampleCommandCount); }
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            RecordCommand(command);
            return result;
        }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            RecordCommand(command);
            return ValueTask.FromResult(result);
        }
        public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
        {
            Interlocked.Increment(ref commandCount);
            if (inSample) Interlocked.Increment(ref sampleCommandCount);
            return new CountingReader(result, command.CommandText, CountRows);
        }
        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref commandCount);
            if (inSample) Interlocked.Increment(ref sampleCommandCount);
            return ValueTask.FromResult<DbDataReader>(new CountingReader(result, command.CommandText, CountRows));
        }
        private void CountRows(string commandText, int rows)
        {
            var key = commandText.Contains("Vacaciones_Movimientos", StringComparison.OrdinalIgnoreCase) ? "Movements"
                : commandText.Contains("Vacaciones_LedgerFinal", StringComparison.OrdinalIgnoreCase) ? "Ledger"
                : commandText.Contains("Vacaciones_ApiBuk", StringComparison.OrdinalIgnoreCase) ? "BukEarned"
                : commandText.Contains("Solicitud_Asignaciones", StringComparison.OrdinalIgnoreCase) ? "Assignments"
                : commandText.Contains("Solicitudes_Vacaciones", StringComparison.OrdinalIgnoreCase) ? "Requests"
                : commandText.Contains("EmpleadoPeriodos", StringComparison.OrdinalIgnoreCase) ? "EmployeePeriods"
                : commandText.Contains("Acuerdos_Compra", StringComparison.OrdinalIgnoreCase) ? "Purchases"
                : commandText.Contains("Convenios_Acumulacion", StringComparison.OrdinalIgnoreCase) ? "Accumulations"
                : commandText.Contains("Indicadores_Ciclo_Excepcion", StringComparison.OrdinalIgnoreCase) ? "IndicatorExceptions"
                : commandText.Contains("Remuneraciones_Historico_Auditoria", StringComparison.OrdinalIgnoreCase) ? "Audit"
                : commandText.Contains("Empleados", StringComparison.OrdinalIgnoreCase) ? "Employees"
                : "Other";
            rowCounts.AddOrUpdate(key, rows, (_, current) => current + rows);
        }
        private void RecordCommand(DbCommand command)
        {
            var count = command.Parameters.Count;
            int seen;
            while (count > (seen = Volatile.Read(ref maxParameterCount))
                   && Interlocked.CompareExchange(ref maxParameterCount, count, seen) != seen) { }
            if (command.CommandText.Contains("OPENJSON", StringComparison.OrdinalIgnoreCase))
                Interlocked.Increment(ref openJsonCommands);
        }
    }

    private sealed class CountingReader(DbDataReader inner, string commandText, Action<string, int> onComplete) : DbDataReader
    {
        private int rows;
        private bool completed;
        private void Complete() { if (completed) return; completed = true; onComplete(commandText, rows); }
        public override bool Read() { var value = inner.Read(); if (value) rows++; else Complete(); return value; }
        public override async Task<bool> ReadAsync(CancellationToken cancellationToken) { var value = await inner.ReadAsync(cancellationToken); if (value) rows++; else Complete(); return value; }
        public override bool NextResult() { Complete(); rows = 0; completed = false; return inner.NextResult(); }
        public override async Task<bool> NextResultAsync(CancellationToken cancellationToken) { Complete(); rows = 0; completed = false; return await inner.NextResultAsync(cancellationToken); }
        public override void Close() { Complete(); inner.Close(); }
        protected override void Dispose(bool disposing) { Complete(); if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { Complete(); await inner.DisposeAsync(); GC.SuppressFinalize(this); }
        public override int Depth => inner.Depth;
        public override int FieldCount => inner.FieldCount;
        public override bool HasRows => inner.HasRows;
        public override bool IsClosed => inner.IsClosed;
        public override int RecordsAffected => inner.RecordsAffected;
        public override object this[int ordinal] => inner[ordinal];
        public override object this[string name] => inner[name];
        public override bool GetBoolean(int ordinal) => inner.GetBoolean(ordinal);
        public override byte GetByte(int ordinal) => inner.GetByte(ordinal);
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
        public override char GetChar(int ordinal) => inner.GetChar(ordinal);
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
        public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);
        public override DateTime GetDateTime(int ordinal) => inner.GetDateTime(ordinal);
        public override decimal GetDecimal(int ordinal) => inner.GetDecimal(ordinal);
        public override double GetDouble(int ordinal) => inner.GetDouble(ordinal);
        public override Type GetFieldType(int ordinal) => inner.GetFieldType(ordinal);
        public override float GetFloat(int ordinal) => inner.GetFloat(ordinal);
        public override Guid GetGuid(int ordinal) => inner.GetGuid(ordinal);
        public override short GetInt16(int ordinal) => inner.GetInt16(ordinal);
        public override int GetInt32(int ordinal) => inner.GetInt32(ordinal);
        public override long GetInt64(int ordinal) => inner.GetInt64(ordinal);
        public override string GetName(int ordinal) => inner.GetName(ordinal);
        public override int GetOrdinal(string name) => inner.GetOrdinal(name);
        public override string GetString(int ordinal) => inner.GetString(ordinal);
        public override object GetValue(int ordinal) => inner.GetValue(ordinal);
        public override int GetValues(object[] values) => inner.GetValues(values);
        public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);
        public override T GetFieldValue<T>(int ordinal) => inner.GetFieldValue<T>(ordinal);
        public override Task<T> GetFieldValueAsync<T>(int ordinal, CancellationToken cancellationToken) => inner.GetFieldValueAsync<T>(ordinal, cancellationToken);
        public override System.Collections.IEnumerator GetEnumerator() => inner.GetEnumerator();
    }
}
