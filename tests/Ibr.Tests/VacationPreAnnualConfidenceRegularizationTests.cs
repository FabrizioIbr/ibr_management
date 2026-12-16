using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationPreAnnualConfidenceRegularizationTests : IAsyncLifetime
{
    private const int EmployeeId = 17093;
    private const string Vinculo = "BUK:17093:2026-12-01";
    private static readonly DateOnly HireDate = new(2026, 12, 1);
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
    private DbContextOptions<IbrDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => _clock.GetUtcNow().UtcDateTime);
        _connection.CreateFunction("sysutcdatetime", () => _clock.GetUtcNow().UtcDateTime);
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        await SeedAsync(db);
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task DryRun_propone_Media_para_truncas_C3_validas_antes_del_primer_derecho_anual()
    {
        var plan = Assert.Single((await CreateService().RunAsync([EmployeeId], apply: false)).Employees);

        Assert.Equal("2026-2027", plan.CurrentPeriod);
        Assert.Equal(0m, plan.GanadasC3);
        Assert.Equal(1.25m, plan.TruncasC3);
        Assert.Equal(1.25m, plan.ReconocidasMovimientos);
        Assert.Equal(0m, plan.TruncasDelta);
        Assert.Equal(0, plan.FifoReassignments);
        Assert.Equal("Baja", plan.OriginalConfidence);
        Assert.Equal("Media", plan.ProposedConfidence);
        Assert.False(plan.ReviewRelaxed);

        await using var verify = new IbrDbContext(_options);
        Assert.Equal("Baja", (await verify.LedgerFinales.SingleAsync(row => row.Id == 33000)).Confidence);
        Assert.Equal(1, await verify.VacationMovements.CountAsync(row => row.EmployeeId == EmployeeId));
    }

    [Fact]
    public async Task DryRun_conserva_Baja_si_la_consulta_C3_no_es_completa_y_valida()
    {
        await using (var db = new IbrDbContext(_options))
        {
            var latest = await db.VacationConsolidationEvidences.SingleAsync(row => row.Id == 1145);
            latest.QueryResult = VacationConsolidationEvidenceResult.Incomplete;
            await db.SaveChangesAsync();
        }

        var plan = Assert.Single((await CreateService().RunAsync([EmployeeId], apply: false)).Employees);

        Assert.Equal("Baja", plan.ProposedConfidence);
        Assert.Equal(0m, plan.TruncasDelta);
    }

    [Fact]
    public async Task DryRun_conserva_Baja_si_las_truncas_C3_no_concuerdan_con_los_movimientos()
    {
        await using (var db = new IbrDbContext(_options))
        {
            var movement = await db.VacationMovements.SingleAsync(row => row.EmployeeId == EmployeeId);
            movement.Days = 1.20m;
            await db.SaveChangesAsync();
        }

        var plan = Assert.Single((await CreateService().RunAsync([EmployeeId], apply: false)).Employees);

        Assert.Equal(0.05m, plan.TruncasDelta);
        Assert.Equal("Baja", plan.ProposedConfidence);
    }

    private VacationLedgerRegularizationService CreateService() =>
        new(new TestDbContextFactory(_options), _clock);

    private async Task SeedAsync(IbrDbContext db)
    {
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId,
            CompanyId = 2,
            FullName = "Raquel",
            Email = "17093@example.test",
            Status = "activo",
            HireDate = HireDate,
        });
        db.PeriodosApiBuk.Add(new VacationApiBuk
        {
            Id = 1145,
            EmployeeId = EmployeeId,
            VacationDefinitionId = 8,
            PeriodStartDate = HireDate,
            PeriodEndDate = null,
            EarnedDays = 1.25m,
            IsProportional = true,
            Compensated = false,
            SyncedAt = _clock.UtcStamp(),
        });
        db.VacationMovements.Add(new VacationMovement
        {
            Id = 27352,
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Truncas,
            Bag = VacationMovementBag.Truncas,
            Period = "2026-2027",
            Date = HireDate,
            Days = 1.25m,
            State = VacationMovementState.Vigente,
            VinculoLaboralId = Vinculo,
            EarningPeriodId = "2026-2027",
            SourceSystem = VacationMovementSource.Buk,
            SourceRecordKey = "BukOnboarding:8:2026-12-01:True:False",
            PostingKey = "BukOnboarding:17093:2026-2027:1145",
            CreatedBy = "Sincronización Buk",
            CreatedAt = _clock.UtcStamp(),
        });
        db.LedgerFinales.AddRange(
            new VacationLedgerFinal
            {
                Id = 33000,
                EmployeeId = EmployeeId,
                VinculoLaboralId = Vinculo,
                EarningPeriodId = "2026-2027",
                Period = "2026-2027",
                BagType = VacationMovementBag.Truncas,
                EarnedDays = 1.25m,
                TruncatedDays = 1.25m,
                PendingBalance = 1.25m,
                Confidence = "Baja",
                IsCurrent = true,
                CalculatedAt = _clock.UtcStamp(),
            },
            new VacationLedgerFinal
            {
                Id = 33001,
                EmployeeId = EmployeeId,
                Period = "2025-2026",
                BagType = VacationLedgerCategory.Legales,
                IsCurrent = true,
                CalculatedAt = _clock.UtcStamp(),
            });
        db.VacationConsolidationEvidences.AddRange(
            QueryEvidence(620, new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc)),
            QueryEvidence(1145, new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc)));
        await db.SaveChangesAsync();
    }

    private static VacationConsolidationEvidence QueryEvidence(long id, DateTime queriedAt) => new()
    {
        Id = id,
        EmployeeId = EmployeeId,
        VinculoLaboralId = Vinculo,
        EarningPeriodId = "2026-2027",
        // IntegrationRunId intentionally omitted: the isolated SQLite fixture does not model runs.
        QueriedAt = queriedAt,
        QueryResult = VacationConsolidationEvidenceResult.CompleteValid,
        IsComplete = true,
        NormalizedEvidenceJson = "[{\"vacation_definition_id\":8,\"period_start_date\":\"2026-12-01\",\"earned_days\":1.25,\"proportional\":true,\"compensated\":false}]",
        Fingerprint = new string('A', 64),
        Evaluation = VacationConsolidationEvidenceEvaluation.NoEvidence,
    };

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options)
        : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new IbrDbContext(options));
    }
}
