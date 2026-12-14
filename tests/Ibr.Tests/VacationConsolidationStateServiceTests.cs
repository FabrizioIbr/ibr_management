using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationConsolidationStateServiceTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private DbContextOptions<IbrDbContext> _options = null!;
    private readonly FixedClock _clock = new(new DateTimeOffset(2027, 12, 9, 17, 0, 0, TimeSpan.Zero));

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => _clock.GetUtcNow().UtcDateTime);
        _connection.CreateFunction("sysutcdatetime", () => _clock.GetUtcNow().UtcDateTime);
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true });
        db.Employees.Add(new Employee
        {
            EmployeeId = 17245,
            CompanyId = 2,
            FullName = "Empleado de prueba",
            Email = "17245@example.test",
            Status = "activo",
            HireDate = new DateOnly(2020, 12, 7),
        });
        db.VacationDefinitions.Add(new VacationDefinition { DefinitionId = 8, Code = "legal", Name = "Legales" });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Seguimiento_guarda_evidencia_inmutable_convalida_y_deriva_cambios_a_revision()
    {
        var factory = new TestFactory(_options);
        var service = new VacationConsolidationStateService(factory, _clock);
        await service.EnsurePendingAsync(17245, "V-17245", "2026-2027", new DateOnly(2026, 12, 7));
        await service.EnsurePendingAsync(17245, "V-17245", "2026-2027", new DateOnly(2026, 12, 7));
        Assert.Equal(1, await CountAsync(db => db.VacationConsolidationTrackings.CountAsync()));

        await using (var db = await factory.CreateDbContextAsync())
        {
            await service.RecordQueryAsync(db, 17245, [Evidence(29.5833m)],
                VacationConsolidationEvidenceResult.CompleteValid, true, null, null);
            db.VacationClosures.Add(new VacationClosure
            {
                EmployeeId = 17245,
                VinculoLaboralId = "V-17245",
                EarningPeriodId = "2026-2027",
                Period = "2026-2027",
                CutoffDate = new DateOnly(2026, 12, 8),
                EarnedDays = 29.5833m,
                TakenDays = 5m,
                RecognizedRights = 28.08m,
                ClosingBalance = 24.5833m,
                ClosedAt = _clock.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();
            await service.MarkClosedPeriodsAsync(db, 17245, ["2026-2027"], new DateOnly(2026, 12, 9));
        }

        var tracking = await ReadTrackingAsync(factory);
        Assert.Equal(VacationConsolidationTrackingStatus.PendingConvalidation, tracking.Status);
        Assert.Equal(new DateOnly(2027, 12, 10), tracking.ConvalidationDueDate);
        Assert.Equal(29.5833m, await ReadDecimalAsync(factory, "SELECT DiasEfectivosObservados FROM Vacaciones_Consolidacion_Evidencia"));

        _clock.Advance(TimeSpan.FromDays(1));
        await using (var db = await factory.CreateDbContextAsync())
            await service.RecordQueryAsync(db, 17245, [Evidence(29.5833m)],
                VacationConsolidationEvidenceResult.CompleteValid, true, null, null);
        tracking = await ReadTrackingAsync(factory);
        Assert.Equal(VacationConsolidationTrackingStatus.Validated, tracking.Status);
        Assert.Equal(new DateOnly(2027, 12, 10), tracking.ValidatedAt);

        await using (var db = await factory.CreateDbContextAsync())
            await service.RecordQueryAsync(db, 17245, [Evidence(29.5834m)],
                VacationConsolidationEvidenceResult.CompleteValid, true, null, null);
        tracking = await ReadTrackingAsync(factory);
        Assert.Equal(VacationConsolidationTrackingStatus.ReviewRequired, tracking.Status);
        Assert.Equal(29.5833m, await ReadDecimalAsync(factory, "SELECT DiasDevengados FROM Vacaciones_Cierres"));
        Assert.Equal(3, await CountAsync(db => db.VacationConsolidationEvidences.CountAsync()));
    }

    [Fact]
    public async Task Ausencia_y_error_no_se_convierten_en_derecho_cero_ni_cambian_el_estado()
    {
        var factory = new TestFactory(_options);
        var service = new VacationConsolidationStateService(factory, _clock);
        await service.EnsurePendingAsync(17245, "V-17245", "2026-2027", new DateOnly(2026, 12, 7));
        await using (var db = await factory.CreateDbContextAsync())
        {
            await service.RecordQueryAsync(db, 17245, [], VacationConsolidationEvidenceResult.Empty,
                true, null, null);
            await service.RecordQueryAsync(db, 17245, null, VacationConsolidationEvidenceResult.QueryError,
                false, null, "Error HTTP");
        }
        var tracking = await ReadTrackingAsync(factory);
        Assert.Equal(VacationConsolidationTrackingStatus.PendingEvidence, tracking.Status);
        Assert.Null(tracking.ClosureId);
        Assert.Null(tracking.AcceptedEvidenceId);
        Assert.Equal(2, tracking.AttemptCount);
        Assert.Equal(2, await CountAsync(db => db.VacationConsolidationEvidences.CountAsync()));
    }

    [Fact]
    public async Task Sin_tracking_persiste_el_feed_C3_y_evidencia_de_respuesta_vacia_en_una_unidad()
    {
        var factory = new TestFactory(_options);
        var service = new VacationConsolidationStateService(factory, _clock);
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = 17245, PeriodStartDate = new DateOnly(2026, 12, 7),
                EarnedDays = 29m, SyncedAt = _clock.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            await service.RecordQueryAsync(db, 17245, [], VacationConsolidationEvidenceResult.Empty,
                true, null, null, preparePersistentFeed: (context, _) =>
                {
                    context.PeriodosApiBuk.RemoveRange(context.PeriodosApiBuk.Where(row => row.EmployeeId == 17245));
                    return Task.CompletedTask;
                });
        }

        Assert.Equal(0, await CountAsync(db => db.PeriodosApiBuk.CountAsync()));
        var evidence = await ReadUntrackedEvidenceAsync(factory);
        Assert.Null(evidence.TrackingId);
        Assert.Equal(VacationConsolidationEvidenceResult.Empty, evidence.QueryResult);
        Assert.True(evidence.IsComplete);
        Assert.Equal("BUK:17245:2020-12-07", evidence.VinculoLaboralId);
        Assert.Equal("2027-2028", evidence.EarningPeriodId);
    }

    private static BukEarnedVacation Evidence(decimal days) => new()
    {
        VacationDefinitionId = 8,
        PeriodStartDate = "2026-12-07",
        EarnedDays = days,
        Proportional = false,
        Compensated = false,
    };

    private async Task<int> CountAsync(Func<IbrDbContext, Task<int>> count)
    {
        await using var db = new IbrDbContext(_options);
        return await count(db);
    }

    private static async Task<decimal> ReadDecimalAsync(TestFactory factory, string sql)
    {
        await using var db = await factory.CreateDbContextAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        await db.Database.OpenConnectionAsync();
        return Convert.ToDecimal(await command.ExecuteScalarAsync());
    }

    private static async Task<VacationConsolidationTracking> ReadTrackingAsync(TestFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.VacationConsolidationTrackings.SingleAsync();
    }

    private static async Task<VacationConsolidationEvidence> ReadUntrackedEvidenceAsync(TestFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.VacationConsolidationEvidences.SingleAsync(row => row.TrackingId == null);
    }

    private sealed class TestFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new IbrDbContext(options));
    }
}
