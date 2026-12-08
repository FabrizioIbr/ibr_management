using Ibr.Application.Buk;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class VacationConsolidationOrchestratorTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private DbContextOptions<IbrDbContext> _options = null!;
    private TestFactory _factory = null!;
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 9, 17, 0, 0, TimeSpan.Zero));
    private readonly FakeBukApi _api = new();

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => _clock.GetUtcNow().UtcDateTime);
        _connection.CreateFunction("sysutcdatetime", () => _clock.GetUtcNow().UtcDateTime);
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _factory = new TestFactory(_options);
        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        db.VacationDefinitions.Add(new VacationDefinition { DefinitionId = 8, Code = "legal", Name = "Legales" });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Solo_consulta_colaboradores_con_periodo_local_candidato_y_consolida_idempotentemente()
    {
        await SeedEmployeeAsync(17245, new DateOnly(2025, 12, 7), movements: true);
        await SeedEmployeeAsync(17246, new DateOnly(2025, 12, 7), movements: false);
        _api.Feeds[17245] = [Evidence(17245, "2025-12-07", 30m)];
        var orchestrator = CreateOrchestrator();

        var first = await orchestrator.RunAsync(41);

        Assert.Equal(1, first.EmployeesQueried);
        Assert.Equal(1, _api.Calls[17245]);
        Assert.False(_api.Calls.ContainsKey(17246));
        Assert.Equal(1, first.PeriodsClosed);
        Assert.Equal(1, await CountAsync(db => db.VacationClosures.CountAsync(row => row.EmployeeId == 17245)));
        Assert.Equal(0, await CountAsync(db => db.VacationClosures.CountAsync(row => row.EmployeeId == 17246)));
        Assert.Equal(VacationConsolidationTrackingStatus.PendingConvalidation,
            await ReadTrackingStatusAsync(17245));
        Assert.Equal(VacationFractionationPolicy.FixedFlexible7815,
            (await new VacationFractionationPolicyService(_factory, VacationSystemWriteGuard.Instance, _clock)
                .GetAsync(17245, "BUK:17245:2025-12-07", "2025-2026"))?.Policy);
        var adoptionReplay = await new VacationFractionationPolicyService(
                _factory, VacationSystemWriteGuard.Instance, _clock)
            .AdoptNewlyConsolidatedPeriodsAsync(17245, ["2025-2026"]);
        Assert.Equal("YaAdoptada", Assert.Single(adoptionReplay).Status);
        Assert.Equal(1, await CountAsync(db => db.VacationFractionationPolicies.CountAsync(row => row.EmployeeId == 17245)));

        // El mismo colaborador sigue candidato para D+2, pero la segunda lectura no duplica el cierre.
        var movementCount = await CountAsync(db => db.VacationMovements.CountAsync(row => row.EmployeeId == 17245));
        await orchestrator.RunAsync(41);
        Assert.Equal(movementCount, await CountAsync(db => db.VacationMovements.CountAsync(row => row.EmployeeId == 17245)));
        Assert.Equal(1, _api.Calls[17245]); // NextCheckAt protege el intervalo hasta la convalidación.

        _clock.Advance(TimeSpan.FromHours(13));
        var validated = await orchestrator.RunAsync(41);
        Assert.Equal(1, validated.PeriodsValidated);
        Assert.Equal(2, _api.Calls[17245]);
        Assert.Equal(VacationConsolidationTrackingStatus.Validated,
            await ReadTrackingStatusAsync(17245));
    }

    [Fact]
    public async Task Error_individual_se_registra_y_el_lote_continua_con_el_siguiente_colaborador()
    {
        await SeedEmployeeAsync(17245, new DateOnly(2025, 12, 7), movements: true);
        await SeedEmployeeAsync(17247, new DateOnly(2025, 12, 7), movements: true);
        _api.Errors.Add(17245);
        _api.Feeds[17247] = [Evidence(17247, "2025-12-07", 30m)];

        var result = await CreateOrchestrator().RunAsync(41);

        Assert.Equal(2, result.EmployeesQueried);
        Assert.Equal(1, result.EmployeesFailed);
        Assert.Equal(0, await CountAsync(db => db.VacationClosures.CountAsync(row => row.EmployeeId == 17245)));
        Assert.Equal(1, await CountAsync(db => db.VacationClosures.CountAsync(row => row.EmployeeId == 17247)));
        Assert.Equal(VacationConsolidationTrackingStatus.PendingEvidence,
            await ReadTrackingStatusAsync(17245));
        Assert.Equal(VacationConsolidationEvidenceResult.QueryError,
            await ReadLastEvidenceResultAsync(17245));

        _api.Errors.Remove(17245);
        _api.Feeds[17245] = [Evidence(17245, "2025-12-07", 30m)];
        _clock.Advance(TimeSpan.FromDays(1));
        var retry = await CreateOrchestrator().RunAsync(41);
        Assert.Equal(1, retry.PeriodsClosed);
        Assert.Equal(2, _api.Calls[17245]);
        Assert.Equal(1, await CountAsync(db => db.VacationClosures.CountAsync(row => row.EmployeeId == 17245)));
    }

    [Fact]
    public async Task Feed_ambiguo_se_registra_como_conflicto_y_bloquea_consolidacion()
    {
        await SeedEmployeeAsync(17245, new DateOnly(2025, 12, 7), movements: true);
        var link = "BUK:17245:2025-12-07";
        var state = new VacationConsolidationStateService(_factory, _clock);
        await state.EnsurePendingAsync(17245, link, "2025-2026", new DateOnly(2025, 12, 7));
        _api.Feeds[17245] =
        [
            Evidence(17245, "2025-12-07", 3m),
            Evidence(17245, "2025-12-07", 27m),
        ];
        var movementsBefore = await CountAsync(db => db.VacationMovements.CountAsync(row => row.EmployeeId == 17245));

        var result = await CreateOrchestrator().RunAsync(41);

        Assert.Equal(0, result.PeriodsClosed);
        Assert.Equal(0, await CountAsync(db => db.VacationClosures.CountAsync(row => row.EmployeeId == 17245)));
        Assert.Equal(movementsBefore, await CountAsync(db => db.VacationMovements.CountAsync(row => row.EmployeeId == 17245)));
        Assert.Equal(VacationConsolidationEvidenceResult.Ambiguous,
            await ReadLastEvidenceResultAsync(17245));
        Assert.Equal(VacationConsolidationEvidenceEvaluation.Conflict,
            await ReadLastEvidenceEvaluationAsync(17245));
    }

    [Fact]
    public async Task Recupera_cierre_existente_solo_con_identidad_y_evidencia_fresca_sin_movimientos_duplicados()
    {
        await SeedEmployeeAsync(17245, new DateOnly(2025, 12, 7), movements: true);
        _api.Feeds[17245] = [Evidence(17245, "2025-12-07", 30m)];
        var state = new VacationConsolidationStateService(_factory, _clock);
        var link = "BUK:17245:2025-12-07";
        await state.EnsurePendingAsync(17245, link, "2025-2026", new DateOnly(2025, 12, 7));
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.VacationClosures.Add(new VacationClosure
            {
                EmployeeId = 17245, VinculoLaboralId = link, EarningPeriodId = "2025-2026",
                Period = "2025-2026", CutoffDate = new DateOnly(2026, 12, 6), EarnedDays = 30m,
                RecognizedRights = 28.08m, TakenDays = 5m, ClosingBalance = 25m,
                ClosedAt = _clock.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();
        }
        var before = await CountAsync(db => db.VacationMovements.CountAsync(row => row.EmployeeId == 17245));

        await CreateOrchestrator().RunAsync(41);

        Assert.Equal(before, await CountAsync(db => db.VacationMovements.CountAsync(row => row.EmployeeId == 17245)));
        Assert.Equal(VacationConsolidationTrackingStatus.PendingConvalidation,
            await ReadTrackingStatusAsync(17245));
        Assert.Equal(1, await CountAsync(db => db.VacationClosures.CountAsync(row => row.EmployeeId == 17245)));
    }

    private VacationConsolidationOrchestrator CreateOrchestrator()
    {
        var state = new VacationConsolidationStateService(_factory, _clock);
        var sync = new VacationSyncService(_factory, _api,
            Options.Create(new BukOptions { CompanyId = 2 }), NullLogger<VacationSyncService>.Instance,
            _clock, consolidationState: state);
        var movement = new VacationMovementService(_factory, VacationSystemWriteGuard.Instance, _clock);
        return new VacationConsolidationOrchestrator(_factory, sync, state, new TestCoordinator(), movement,
            _clock, NullLogger<VacationConsolidationOrchestrator>.Instance,
            Options.Create(new VacationConsolidationOptions()),
            new VacationFractionationPolicyService(_factory, VacationSystemWriteGuard.Instance, _clock));
    }

    private async Task SeedEmployeeAsync(int id, DateOnly hireDate, bool movements)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.Employees.Add(new Employee
        {
            EmployeeId = id, CompanyId = 2, FullName = $"Empleado {id}", Email = $"{id}@example.test",
            Status = "activo", HireDate = hireDate,
        });
        if (movements)
        {
            var link = $"BUK:{id}:{hireDate:yyyy-MM-dd}";
            db.VacationMovements.AddRange(
                new VacationMovement
                {
                    EmployeeId = id, Type = VacationMovementType.Ajuste, Bag = VacationMovementBag.Truncas,
                    Period = "2025-2026", Date = new DateOnly(2026, 12, 6), Days = 28.08m,
                    ReferenceType = VacationMovementReference.Apertura, State = VacationMovementState.Vigente,
                    CreatedBy = "test", CreatedAt = _clock.UtcStamp(), VinculoLaboralId = link,
                    EarningPeriodId = "2025-2026", SourceSystem = VacationMovementSource.Opening,
                    SourceRecordKey = VacationOpeningComponent.Truncas,
                },
                new VacationMovement
                {
                    EmployeeId = id, Type = VacationMovementType.Goce, Bag = VacationMovementBag.Legales,
                    Period = "2025-2026", Date = new DateOnly(2026, 12, 5), Days = -5m,
                    ReferenceType = VacationMovementReference.Solicitud, ReferenceId = id,
                    State = VacationMovementState.Vigente, CreatedBy = "test", CreatedAt = _clock.UtcStamp(),
                    VinculoLaboralId = link, EarningPeriodId = "2025-2026",
                });
        }
        await db.SaveChangesAsync();
    }

    private static BukEarnedVacation Evidence(int id, string start, decimal days) => new()
    {
        VacationDefinitionId = 8, PeriodStartDate = start, EarnedDays = days,
        Proportional = false, Compensated = false,
    };

    private async Task<int> CountAsync(Func<IbrDbContext, Task<int>> query)
    {
        await using var db = await _factory.CreateDbContextAsync();
        return await query(db);
    }

    private async Task<string> ReadTrackingStatusAsync(int employeeId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        return await db.VacationConsolidationTrackings.Where(row => row.EmployeeId == employeeId)
            .Select(row => row.Status).SingleAsync();
    }

    private async Task<string> ReadLastEvidenceResultAsync(int employeeId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        return await db.VacationConsolidationEvidences.Where(row => row.EmployeeId == employeeId)
            .OrderByDescending(row => row.Id).Select(row => row.QueryResult).FirstAsync();
    }

    private async Task<string> ReadLastEvidenceEvaluationAsync(int employeeId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        return await db.VacationConsolidationEvidences.Where(row => row.EmployeeId == employeeId)
            .OrderByDescending(row => row.Id).Select(row => row.Evaluation).FirstAsync();
    }

    private sealed class TestFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class TestCoordinator : IVacationBukFeedCoordinator
    {
        public Task<IAsyncDisposable> EnterAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IAsyncDisposable>(new Lease());
        private sealed class Lease : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }
    }

    private sealed class FakeBukApi : IBukApiClient
    {
        public Dictionary<int, IReadOnlyList<BukEarnedVacation>> Feeds { get; } = [];
        public Dictionary<int, int> Calls { get; } = [];
        public HashSet<int> Errors { get; } = [];
        public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken)
        {
            Calls[employeeId] = Calls.GetValueOrDefault(employeeId) + 1;
            if (Errors.Contains(employeeId)) throw new InvalidOperationException("Error de Buk simulado");
            return Task.FromResult(Feeds.GetValueOrDefault(employeeId, []));
        }
        public Task<IReadOnlyList<BukArea>> GetAreasAsync(int c, CancellationToken t) => Task.FromResult<IReadOnlyList<BukArea>>([]);
        public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int c, CancellationToken t) => Task.FromResult<IReadOnlyList<BukCargo>>([]);
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int c, CancellationToken t) => Task.FromResult<IReadOnlyList<BukEmployee>>([]);
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(int c, string p, CancellationToken t) => Task.FromResult<IReadOnlyList<BukEmployee>>([]);
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(int c, string d, CancellationToken t) => Task.FromResult<IReadOnlyList<BukEmployee>>([]);
        public Task<BukEmployee?> GetEmployeeAsync(int c, int id, CancellationToken t) => Task.FromResult<BukEmployee?>(null);
        public Task<BukEmployeeLookup> LookupEmployeeAsync(int c, int id, CancellationToken t) => Task.FromResult(new BukEmployeeLookup(BukEmployeeLookupStatus.NotFound));
        public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(int c, BukVacationRequestFilter? f, CancellationToken t) => Task.FromResult<IReadOnlyList<BukVacationRequest>>([]);
        public Task<BukVacationRequest?> GetRequestedVacationAsync(int c, int id, CancellationToken t) => Task.FromResult<BukVacationRequest?>(null);
        public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int c, CancellationToken t) => Task.FromResult<IReadOnlyList<BukCompany>>([]);
        public Task<BukVacationsAvailable?> GetAvailableVacationsAsync(int c, int id, CancellationToken t) => Task.FromResult<BukVacationsAvailable?>(null);
        public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(int c, CancellationToken t) => Task.FromResult<IReadOnlyList<BukVacationDefinition>>([]);
    }
}
