using System.Diagnostics;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations.Indicators;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;

namespace Ibr.Tests;

public sealed class IndicatorContextBenchmarkTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Contexto_compartido_por_tamano_y_ciclos()
    {
        foreach (var employees in new[] { 150, 843, 3500 })
        foreach (var cycles in new[] { 1, 3, 5 })
        {
            var result = await MeasureAsync(employees, cycles);
            output.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
        }
    }

    private static async Task<BenchmarkRow> MeasureAsync(int employees, int cycles)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(connection).Options;
        await using (var db = new IbrDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            db.Companies.Add(new Company { CompanyId = 2, Name = "Benchmark", IsActive = true });
            for (var id = 1; id <= employees; id++)
            {
                db.Employees.Add(new Employee
                {
                    EmployeeId = 80000 + id, CompanyId = 2, FullName = $"Colaborador {id}",
                    Email = $"{id}@benchmark.test", DocumentType = "DNI", DocumentNumber = id.ToString(),
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                db.LedgerFinales.Add(new VacationLedgerFinal
                {
                    EmployeeId = 80000 + id, Period = "2026-2027",
                    BagType = VacationLedgerCategory.Legales, MaxUseDate = new DateOnly(2027, 12, 31),
                    PendingBalance = 10m, IsCurrent = true,
                    CalculatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
                });
            }
            await db.SaveChangesAsync();

            var starts = Enumerable.Range(0, cycles).Select(index => new DateOnly(2027, 1 + index, 1)).ToArray();
            foreach (var start in starts)
            {
                db.IndicatorCaptureManifests.Add(new IndicatorCaptureManifest
                {
                    Anio = (short)start.Year, Mes = (byte)start.Month, CicloHito = "apertura",
                    VersionCalculo = 2, CapturaVersion = 1, FechaFotografia = null,
                    InicioHorizonte = start, FinHorizonte = start.AddMonths(3).AddDays(-1),
                    FechaProgramada = start.AddDays(4), FechaReferencia = start.AddDays(4),
                    Estado = "Capturada", UniversoEsperado = employees, FilasCapturadas = employees,
                    UniversoEvaluado = employees, Finalizada = true
                });
            }
            await db.SaveChangesAsync();

            var ledgerIds = await db.LedgerFinales.AsNoTracking()
                .ToDictionaryAsync(row => row.EmployeeId, row => row.Id);
            var snapshots = new List<IndicatorSnapshot>();
            foreach (var start in starts)
            for (var id = 80001; id <= 80000 + employees; id++)
            {
                snapshots.Add(new IndicatorSnapshot
                {
                    Anio = (short)start.Year, Mes = (byte)start.Month, EmployeeId = id,
                    CicloHito = "apertura", VersionCalculo = 2, CapturaVersion = 1,
                    FechaFotografia = null, DiasNecesarios = 10m,
                    ActualizadoEn = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
                });
            }
            db.IndicatorSnapshots.AddRange(snapshots);
            await db.SaveChangesAsync();
            foreach (var snapshot in snapshots)
            {
                db.IndicatorSnapshotNeedDetails.Add(new IndicatorSnapshotNeedDetail
                {
                    SnapshotId = snapshot.SnapshotId, EmployeeId = snapshot.EmployeeId,
                    LedgerId = ledgerIds[snapshot.EmployeeId], Periodo = "2026-2027",
                    EarningPeriodId = "2026-2027", Bolsa = VacationLedgerCategory.Legales,
                    FechaVencimiento = new DateOnly(2027, 12, 31), Clasificacion = "por-vencer",
                    DiasNecesarios = 10m, InicioHorizonte = new DateOnly(snapshot.Anio, snapshot.Mes, 1),
                    FinHorizonte = new DateOnly(snapshot.Anio, snapshot.Mes, 1).AddMonths(3).AddDays(-1),
                    NeedKey = IndicatorNeedProjector.BuildKey(snapshot.EmployeeId, null, "2026-2027",
                        "2026-2027", VacationLedgerCategory.Legales, new DateOnly(2027, 12, 31))
                });
            }
            await db.SaveChangesAsync();
        }

        var interceptor = new CountingCommandInterceptor();
        var measuredOptions = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(connection).AddInterceptors(interceptor).Options;
        var service = new IndicatorSnapshotService(
            new TestDbContextFactory(measuredOptions),
            new FixedClock(new DateTimeOffset(2027, 6, 5, 12, 0, 0, TimeSpan.Zero)),
            new FakeSettings());
        interceptor.Reset();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var before = GC.GetTotalAllocatedBytes(precise: true);
        var timer = Stopwatch.StartNew();
        var results = await service.CapturePendingAsync();
        timer.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        return new BenchmarkRow(employees, cycles, results.Count,
            results.Sum(item => item.Empleados), interceptor.Count,
            Math.Round(timer.Elapsed.TotalMilliseconds, 2),
            Math.Round(allocated / 1024d / 1024d, 2));
    }

    private sealed record BenchmarkRow(
        int Employees, int Cycles, int Captures, int CapturedEmployees,
        int Commands, double ElapsedMs, double AllocatedMB);

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 60);
        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class CountingCommandInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public void Reset() => Interlocked.Exchange(ref _count, 0);
        public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> ReaderExecuting(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
        public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> NonQueryExecuting(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }
}
