using System.Data.Common;
using System.Diagnostics;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations.Indicators;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit.Abstractions;

namespace Ibr.Tests;

public sealed class IndicatorCaptureContextTests(ITestOutputHelper output) : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private readonly CountingCommandInterceptor _interceptor = new();

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        _options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(_interceptor)
            .Options;
        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR contexto", IsActive = true });
        for (var id = 1; id <= 15; id++)
        {
            db.Employees.Add(new Employee
            {
                EmployeeId = 70000 + id, CompanyId = 2, FullName = $"Colaborador {id}",
                Email = $"{id}@context.test", DocumentType = "DNI", DocumentNumber = id.ToString(),
                HireDate = new DateOnly(2020, 1, 1), Status = "activo"
            });
            db.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = 70000 + id, Period = "2026-2027",
                BagType = VacationLedgerCategory.Legales, MaxUseDate = new DateOnly(2027, 12, 31),
                PendingBalance = 10m, IsCurrent = true,
                CalculatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
            });
        }
        await db.SaveChangesAsync();

        var cycles = new[] { new DateOnly(2026, 12, 1), new DateOnly(2027, 1, 1), new DateOnly(2027, 2, 1) };
        foreach (var start in cycles)
        {
            db.IndicatorCaptureManifests.Add(new IndicatorCaptureManifest
            {
                Anio = (short)start.Year, Mes = (byte)start.Month, CicloHito = "apertura",
                VersionCalculo = 2, CapturaVersion = 1, FechaFotografia = null,
                InicioHorizonte = start, FinHorizonte = start.AddMonths(3).AddDays(-1),
                FechaProgramada = start.AddDays(4), FechaReferencia = start.AddDays(4),
                Estado = "Capturada", UniversoEsperado = 15, FilasCapturadas = 15,
                UniversoEvaluado = 15, Finalizada = true
            });
            await db.SaveChangesAsync();
            var manifest = await db.IndicatorCaptureManifests.OrderByDescending(x => x.CaptureId).FirstAsync();
            foreach (var employeeId in Enumerable.Range(70001, 15))
            {
                var snapshot = new IndicatorSnapshot
                {
                    Anio = (short)start.Year, Mes = (byte)start.Month, EmployeeId = employeeId,
                    CicloHito = "apertura", VersionCalculo = 2, CapturaVersion = 1,
                    FechaFotografia = null, DiasNecesarios = 10m,
                    ActualizadoEn = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
                };
                db.IndicatorSnapshots.Add(snapshot);
                await db.SaveChangesAsync();
                db.IndicatorSnapshotNeedDetails.Add(new IndicatorSnapshotNeedDetail
                {
                    SnapshotId = snapshot.SnapshotId, EmployeeId = employeeId,
                    LedgerId = (await db.LedgerFinales.Where(x => x.EmployeeId == employeeId)
                        .Select(x => x.Id).FirstAsync()),
                    Periodo = "2026-2027", VinculoLaboralId = null, EarningPeriodId = "2026-2027",
                    Bolsa = VacationLedgerCategory.Legales, FechaVencimiento = new DateOnly(2027, 12, 31),
                    Clasificacion = "por-vencer", DiasNecesarios = 10m,
                    InicioHorizonte = start, FinHorizonte = start.AddMonths(3).AddDays(-1),
                    NeedKey = IndicatorNeedProjector.BuildKey(employeeId, null, "2026-2027",
                        "2026-2027", VacationLedgerCategory.Legales, new DateOnly(2027, 12, 31))
                });
            }
            await db.SaveChangesAsync();
        }
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Captura_comparte_contexto_y_mide_consultas_tiempo_y_memoria()
    {
        var service = new IndicatorSnapshotService(
            new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2027, 2, 5, 12, 0, 0, TimeSpan.Zero)),
            new FakeSettings());
        _interceptor.Reset();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var timer = Stopwatch.StartNew();
        var results = await service.CapturePendingAsync();
        timer.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;

        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            captures = results.Count,
            employees = results.Sum(result => result.Empleados),
            exceptions = results.Sum(result => result.UniversoIndeterminado),
            commands = _interceptor.Count,
            elapsedMs = Math.Round(timer.Elapsed.TotalMilliseconds, 2),
            allocatedMB = Math.Round(allocated / 1024d / 1024d, 2)
        }));
        Assert.True(results.Count >= 4);
        Assert.True(_interceptor.Count > 0);
    }

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 60);
        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class CountingCommandInterceptor : DbCommandInterceptor
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public void Reset() => Interlocked.Exchange(ref _count, 0);
        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }
}

