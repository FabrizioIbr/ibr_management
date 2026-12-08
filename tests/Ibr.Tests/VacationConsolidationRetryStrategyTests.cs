using System.Data.Common;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

/// <summary>
/// Regresión de la incompatibilidad transaccional de la consolidación vacacional:
/// una transacción iniciada por el usuario con EnableRetryOnFailure activo lanza
/// "does not support user-initiated transactions" al guardar dentro de ella.
/// Se ejecuta contra SQL Server real (no SQLite) porque el defecto depende del
/// proveedor y de su estrategia de reintentos.
/// </summary>
[Collection("SqlServerIntegration")]
public sealed class VacationConsolidationRetryStrategyTests
{
    private const int EmployeeId = 17245;
    private const string Vinculo = "BUK:17245:2025-12-07";
    private const string Period = "2025-2026";
    private static readonly DateOnly Anniversary = new(2025, 12, 7);
    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 12, 9, 17, 0, 0, TimeSpan.Zero));

    [SqlServerFact]
    public async Task Transaccion_manual_bajo_retry_strategy_reproduce_la_excepcion_original()
    {
        await using var database = await TempDatabase.CreateAsync();
        var options = database.Options(enableRetries: true);

        await using var db = new IbrDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync();
        db.VacationConsolidationTrackings.Add(new VacationConsolidationTracking
        {
            EmployeeId = EmployeeId,
            VinculoLaboralId = Vinculo,
            EarningPeriodId = Period,
            AnniversaryDate = Anniversary,
            Status = VacationConsolidationTrackingStatus.PendingEvidence,
            CreatedAt = Clock.UtcStamp(),
            UpdatedAt = Clock.UtcStamp(),
        });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        Assert.Contains("does not support user-initiated transactions", exception.Message);

        await transaction.RollbackAsync();
    }

    [SqlServerFact]
    public async Task RecordQueryAsync_persiste_evidencia_valida_bajo_retry_strategy()
    {
        await using var database = await TempDatabase.CreateAsync();
        var options = database.Options(enableRetries: true);
        await SeedTrackingAsync(options);
        var state = NewState(options);

        await using (var db = new IbrDbContext(options))
        {
            await state.RecordQueryAsync(db, EmployeeId, [Evidence("2025-12-07", 29.5833m)],
                VacationConsolidationEvidenceResult.CompleteValid, isComplete: true,
                integrationRunId: null, errorDetail: null, CancellationToken.None);
        }

        await using var verify = new IbrDbContext(options);
        var evidence = await verify.VacationConsolidationEvidences.SingleAsync(row => row.EmployeeId == EmployeeId);
        Assert.Equal(VacationConsolidationEvidenceResult.CompleteValid, evidence.QueryResult);
        Assert.Equal(VacationConsolidationEvidenceEvaluation.Accepted, evidence.Evaluation);
        Assert.Equal(29.5833m, evidence.EffectiveDaysObserved);

        var tracking = await verify.VacationConsolidationTrackings.SingleAsync(row => row.EmployeeId == EmployeeId);
        Assert.Equal(1, tracking.AttemptCount);
        Assert.NotNull(tracking.LastEvaluatedEvidenceId);
        Assert.Equal(VacationConsolidationTrackingStatus.PendingEvidence, tracking.Status);
    }

    [SqlServerFact]
    public async Task RecordQueryAsync_registra_evidencia_ambigua_como_conflicto_sin_consolidar()
    {
        await using var database = await TempDatabase.CreateAsync();
        var options = database.Options(enableRetries: true);
        await SeedTrackingAsync(options);
        var state = NewState(options);

        await using (var db = new IbrDbContext(options))
        {
            await state.RecordQueryAsync(db, EmployeeId,
                [Evidence("2025-12-07", 3m), Evidence("2025-12-07", 27m)],
                VacationConsolidationEvidenceResult.Ambiguous, isComplete: true,
                integrationRunId: null, errorDetail: null, CancellationToken.None);
        }

        await using var verify = new IbrDbContext(options);
        var evidence = await verify.VacationConsolidationEvidences.SingleAsync(row => row.EmployeeId == EmployeeId);
        Assert.Equal(VacationConsolidationEvidenceEvaluation.Conflict, evidence.Evaluation);
        var tracking = await verify.VacationConsolidationTrackings.SingleAsync(row => row.EmployeeId == EmployeeId);
        Assert.Equal(VacationConsolidationTrackingStatus.EvidenceConflict, tracking.Status);
        Assert.Equal(0, await verify.VacationClosures.CountAsync(row => row.EmployeeId == EmployeeId));
    }

    [SqlServerFact]
    public async Task RecordQueryAsync_participa_de_una_transaccion_externa_reintentable()
    {
        await using var database = await TempDatabase.CreateAsync();
        var options = database.Options(enableRetries: true);
        await SeedTrackingAsync(options);
        var state = NewState(options);

        await using (var db = new IbrDbContext(options))
        {
            var strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync();
                await state.RecordQueryAsync(db, EmployeeId, [Evidence("2025-12-07", 30m)],
                    VacationConsolidationEvidenceResult.CompleteValid, isComplete: true,
                    integrationRunId: null, errorDetail: null, CancellationToken.None);
                await transaction.CommitAsync();
            });
        }

        await using var verify = new IbrDbContext(options);
        Assert.Equal(1, await verify.VacationConsolidationEvidences.CountAsync(row => row.EmployeeId == EmployeeId));
    }

    [SqlServerFact]
    public async Task RecordQueryAsync_hace_rollback_si_falla_la_segunda_persistencia()
    {
        await using var database = await TempDatabase.CreateAsync();
        var seedOptions = database.Options(enableRetries: true);
        await SeedTrackingAsync(seedOptions);
        var options = database.Options(enableRetries: true, new FailOnNthSaveChangesInterceptor(2));
        var state = NewState(options);

        await using (var db = new IbrDbContext(options))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                state.RecordQueryAsync(db, EmployeeId, [Evidence("2025-12-07", 30m)],
                    VacationConsolidationEvidenceResult.CompleteValid, isComplete: true,
                    integrationRunId: null, errorDetail: null, CancellationToken.None));
        }

        await using var verify = new IbrDbContext(seedOptions);
        Assert.Equal(0, await verify.VacationConsolidationEvidences.CountAsync(row => row.EmployeeId == EmployeeId));
        var tracking = await verify.VacationConsolidationTrackings.SingleAsync(row => row.EmployeeId == EmployeeId);
        Assert.Equal(0, tracking.AttemptCount);
        Assert.Null(tracking.LastEvaluatedEvidenceId);
    }

    [SqlServerFact]
    public async Task RecordQueryAsync_reintenta_fallo_tras_el_primer_savechanges_sin_omitir_evidencia()
    {
        await using var database = await TempDatabase.CreateAsync();
        var seedOptions = database.Options(enableRetries: true);
        await SeedTrackingAsync(seedOptions);
        var interceptor = new ThrowOnNthGlobalSaveChangesInterceptor(2);
        var options = database.Options(enableRetries: false, interceptor, useFlakyStrategy: true);
        var state = NewState(options);

        await using (var db = new IbrDbContext(options))
        {
            await state.RecordQueryAsync(db, EmployeeId, [Evidence("2025-12-07", 30m)],
                VacationConsolidationEvidenceResult.CompleteValid, isComplete: true,
                integrationRunId: null, errorDetail: null, CancellationToken.None);
        }

        await using var verify = new IbrDbContext(seedOptions);
        var evidence = await verify.VacationConsolidationEvidences
            .Where(row => row.EmployeeId == EmployeeId).ToListAsync();
        Assert.Single(evidence);
        var tracking = await verify.VacationConsolidationTrackings.SingleAsync(row => row.EmployeeId == EmployeeId);
        Assert.Equal(1, tracking.AttemptCount);
        Assert.Equal(evidence[0].Id, tracking.LastEvaluatedEvidenceId);
    }

    [SqlServerFact]
    public async Task RecordQueryAsync_commit_confirmado_con_perdida_de_confirmacion_no_duplica()
    {
        await using var database = await TempDatabase.CreateAsync();
        var seedOptions = database.Options(enableRetries: true);
        await SeedTrackingAsync(seedOptions);
        var options = database.Options(
            enableRetries: false,
            new ThrowAfterCommitInterceptor(),
            useFlakyStrategy: true);
        var state = NewState(options);

        await using (var db = new IbrDbContext(options))
        {
            await state.RecordQueryAsync(db, EmployeeId, [Evidence("2025-12-07", 30m)],
                VacationConsolidationEvidenceResult.CompleteValid, isComplete: true,
                integrationRunId: null, errorDetail: null, CancellationToken.None);
        }

        await using var verify = new IbrDbContext(seedOptions);
        var evidence = await verify.VacationConsolidationEvidences
            .Where(row => row.EmployeeId == EmployeeId).ToListAsync();
        Assert.Single(evidence);
        var tracking = await verify.VacationConsolidationTrackings.SingleAsync(row => row.EmployeeId == EmployeeId);
        Assert.Equal(1, tracking.AttemptCount);
        Assert.Equal(evidence[0].Id, tracking.LastEvaluatedEvidenceId);
    }

    [SqlServerFact]
    public async Task RecordQueryAsync_permite_consultas_posteriores_legitimas()
    {
        await using var database = await TempDatabase.CreateAsync();
        var options = database.Options(enableRetries: true);
        await SeedTrackingAsync(options);
        var clock = new FixedClock(Clock.GetUtcNow());
        var state = new VacationConsolidationStateService(new TestFactory(options), clock);

        await using (var db = new IbrDbContext(options))
        {
            await state.RecordQueryAsync(db, EmployeeId, [Evidence("2025-12-07", 30m)],
                VacationConsolidationEvidenceResult.CompleteValid, isComplete: true,
                integrationRunId: null, errorDetail: null, CancellationToken.None);
        }

        clock.Advance(TimeSpan.FromHours(1));

        await using (var db = new IbrDbContext(options))
        {
            await state.RecordQueryAsync(db, EmployeeId, [Evidence("2025-12-07", 30m)],
                VacationConsolidationEvidenceResult.CompleteValid, isComplete: true,
                integrationRunId: null, errorDetail: null, CancellationToken.None);
        }

        await using var verify = new IbrDbContext(options);
        var evidence = await verify.VacationConsolidationEvidences
            .Where(row => row.EmployeeId == EmployeeId).OrderBy(row => row.Id).ToListAsync();
        Assert.Equal(2, evidence.Count);
        Assert.NotEqual(evidence[0].QueriedAt, evidence[1].QueriedAt);
        var tracking = await verify.VacationConsolidationTrackings.SingleAsync(row => row.EmployeeId == EmployeeId);
        Assert.Equal(2, tracking.AttemptCount);
        Assert.Equal(evidence[1].Id, tracking.LastEvaluatedEvidenceId);
    }

    [SqlServerFact]
    public async Task RecordQueryAsync_propaga_cancelacion_sin_persistir()
    {
        await using var database = await TempDatabase.CreateAsync();
        var options = database.Options(enableRetries: true);
        await SeedTrackingAsync(options);
        var state = NewState(options);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await using (var db = new IbrDbContext(options))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                state.RecordQueryAsync(db, EmployeeId, [Evidence("2025-12-07", 30m)],
                    VacationConsolidationEvidenceResult.CompleteValid, isComplete: true,
                    integrationRunId: null, errorDetail: null, cancellation.Token));
        }

        await using var verify = new IbrDbContext(options);
        Assert.Equal(0, await verify.VacationConsolidationEvidences.CountAsync(row => row.EmployeeId == EmployeeId));
    }

    [SqlServerFact]
    public async Task Confianza_baja_conserva_el_bloqueo_de_operaciones_automaticas()
    {
        await using var database = await TempDatabase.CreateAsync();
        var options = database.Options(enableRetries: true);
        await SeedEmployeeAsync(options);
        await using (var db = new IbrDbContext(options))
        {
            db.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = EmployeeId,
                Period = "2024-2025",
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 30m,
                CalculatedAt = Clock.UtcStamp(),
                IsCurrent = true,
                Confidence = VacationOpeningReviewPolicy.LowConfidence,
            });
            await db.SaveChangesAsync();
        }

        await using var verify = new IbrDbContext(options);
        Assert.True(await VacationOpeningReviewPolicy.IsBlockedAsync(verify, EmployeeId));
    }

    [SqlServerFact]
    public async Task RecordQueryAsync_reintenta_un_fallo_transitorio_sin_duplicar_evidencia()
    {
        await using var database = await TempDatabase.CreateAsync();
        var seedOptions = database.Options(enableRetries: true);
        await SeedTrackingAsync(seedOptions);
        var interceptor = new ThrowOnceTransientInterceptor();
        var options = database.Options(
            enableRetries: false,
            interceptor,
            useFlakyStrategy: true);
        var state = NewState(options);

        await using (var db = new IbrDbContext(options))
        {
            await state.RecordQueryAsync(db, EmployeeId, [Evidence("2025-12-07", 30m)],
                VacationConsolidationEvidenceResult.CompleteValid, isComplete: true,
                integrationRunId: null, errorDetail: null, CancellationToken.None);
        }

        Assert.True(interceptor.Triggered, "La estrategia no reintentó el fallo transitorio.");
        await using var verify = new IbrDbContext(seedOptions);
        Assert.Equal(1, await verify.VacationConsolidationEvidences.CountAsync(row => row.EmployeeId == EmployeeId));
    }

    private static VacationConsolidationStateService NewState(DbContextOptions<IbrDbContext> options) =>
        new(new TestFactory(options), Clock);

    private static BukEarnedVacation Evidence(string start, decimal days) => new()
    {
        VacationDefinitionId = 8,
        PeriodStartDate = start,
        EarnedDays = days,
        Proportional = false,
        Compensated = false,
    };

    private static async Task SeedTrackingAsync(DbContextOptions<IbrDbContext> options)
    {
        await SeedEmployeeAsync(options);
        await using var db = new IbrDbContext(options);
        db.VacationConsolidationTrackings.Add(new VacationConsolidationTracking
        {
            EmployeeId = EmployeeId,
            VinculoLaboralId = Vinculo,
            EarningPeriodId = Period,
            AnniversaryDate = Anniversary,
            Status = VacationConsolidationTrackingStatus.PendingEvidence,
            NextCheckAt = Clock.UtcStamp(),
            CreatedAt = Clock.UtcStamp(),
            UpdatedAt = Clock.UtcStamp(),
        });
        await db.SaveChangesAsync();
    }

    private static async Task SeedEmployeeAsync(DbContextOptions<IbrDbContext> options)
    {
        await using var db = new IbrDbContext(options);
        if (await db.Employees.AnyAsync(employee => employee.EmployeeId == EmployeeId)) return;
        db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId,
            CompanyId = 2,
            FullName = "Empleado de prueba",
            Email = "17245@example.test",
            Status = "activo",
            HireDate = Anniversary,
        });
        await db.SaveChangesAsync();
    }

    private sealed class TestFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class FailOnNthSaveChangesInterceptor(int failOn) : SaveChangesInterceptor
    {
        private int _count;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _count) == failOn)
                throw new InvalidOperationException("Fallo simulado de persistencia.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class ThrowAfterCommitInterceptor : DbTransactionInterceptor
    {
        private bool _thrown;

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (!_thrown)
            {
                _thrown = true;
                throw new TransientProbeException();
            }
            return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
        }
    }

    private sealed class ThrowOnNthGlobalSaveChangesInterceptor(int throwAt) : SaveChangesInterceptor
    {
        private int _count;
        private bool _thrown;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var current = Interlocked.Increment(ref _count);
            if (!_thrown && current == throwAt)
            {
                _thrown = true;
                throw new TransientProbeException();
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class ThrowOnceTransientInterceptor : SaveChangesInterceptor
    {
        private int _count;
        public bool Triggered { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _count) == 1)
            {
                Triggered = true;
                throw new TransientProbeException();
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class TransientProbeException : Exception;

    /// <summary>Fábrica de estrategia que reintenta <see cref="TransientProbeException"/> una vez.</summary>
    private sealed class FlakyRetryStrategyFactory(ExecutionStrategyDependencies dependencies)
        : IExecutionStrategyFactory
    {
        public IExecutionStrategy Create() => new FlakyRetryStrategy(dependencies);
    }

    private sealed class FlakyRetryStrategy(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, maxRetryCount: 1, maxRetryDelay: TimeSpan.FromSeconds(1))
    {
        public override bool RetriesOnFailure => true;

        protected override bool ShouldRetryOn(Exception exception) => exception is TransientProbeException;

        protected override TimeSpan? GetNextDelay(Exception lastException) => TimeSpan.FromMilliseconds(5);
    }

    [SqlServerFact]
    public Task FetchAndPersist_consistente_cuando_C3_anterior_es_menor() =>
        VerifyFetchAndPersistConsistencyAsync(oldDays: 20m, newDays: 30m);

    [SqlServerFact]
    public Task FetchAndPersist_consistente_cuando_C3_anterior_es_mayor() =>
        VerifyFetchAndPersistConsistencyAsync(oldDays: 30m, newDays: 20m);

    private async Task VerifyFetchAndPersistConsistencyAsync(decimal oldDays, decimal newDays)
    {
        await using var database = await TempDatabase.CreateAsync();
        var seedOptions = database.Options(enableRetries: true);
        await SeedEmployeeAsync(seedOptions);
        long trackingId;
        await using (var seed = new IbrDbContext(seedOptions))
        {
            seed.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = EmployeeId,
                VacationDefinitionId = 8,
                PeriodStartDate = Anniversary,
                PeriodEndDate = Anniversary.AddYears(1).AddDays(-1),
                EarnedDays = oldDays,
                IsProportional = false,
                Compensated = false,
                SyncedAt = Clock.UtcStamp(),
            });
            var seedTracking = new VacationConsolidationTracking
            {
                EmployeeId = EmployeeId,
                VinculoLaboralId = Vinculo,
                EarningPeriodId = Period,
                AnniversaryDate = Anniversary,
                Status = VacationConsolidationTrackingStatus.PendingEvidence,
                CreatedAt = Clock.UtcStamp(),
                UpdatedAt = Clock.UtcStamp(),
            };
            seed.VacationConsolidationTrackings.Add(seedTracking);
            await seed.SaveChangesAsync();
            trackingId = seedTracking.Id;
        }

        // Falla transitoria en el primer SaveChanges y reintenta con un contexto limpio.
        var interceptor = new ThrowOnNthGlobalSaveChangesInterceptor(1);
        var options = database.Options(enableRetries: false, interceptor, useFlakyStrategy: true);
        var factory = new TestFactory(options);
        var state = new VacationConsolidationStateService(factory, Clock);
        var api = new FakeBukApi();
        api.Feeds[EmployeeId] = [Evidence("2025-12-07", newDays)];
        var sync = new VacationSyncService(factory, api, Options.Create(new BukOptions { CompanyId = 2 }),
            NullLogger<VacationSyncService>.Instance, Clock, consolidationState: state);

        await using (var db = new IbrDbContext(options))
        {
            var ids = (await db.VacationConsolidationTrackings
                    .Where(row => row.EmployeeId == EmployeeId)
                    .ToListAsync())
                .Select(row => row.Id)
                .ToHashSet();
            var ok = await sync.FetchAndPersistConsolidationFeedAsync(
                db, connectionId: 1, EmployeeId, integrationRunId: null, ids, CancellationToken.None);
            Assert.True(ok);
        }

        await using var verify = new IbrDbContext(seedOptions);
        var c3 = await verify.PeriodosApiBuk
            .Where(row => row.EmployeeId == EmployeeId && !row.IsProportional).ToListAsync();
        Assert.Single(c3);
        Assert.Equal(newDays, c3[0].EarnedDays); // C3 refleja el feed nuevo, no el anterior.

        var evidence = await verify.VacationConsolidationEvidences
            .Where(row => row.EmployeeId == EmployeeId).ToListAsync();
        Assert.Single(evidence);
        Assert.Equal(newDays, evidence[0].EffectiveDaysObserved);

        var tracking = await verify.VacationConsolidationTrackings.SingleAsync(row => row.Id == trackingId);
        Assert.Equal(1, tracking.AttemptCount);
        Assert.Equal(evidence[0].Id, tracking.LastEvaluatedEvidenceId);
    }

    [SqlServerFact]
    public async Task FetchAndPersist_no_persiste_cambios_ajenos_presentes_en_el_contexto()
    {
        await using var database = await TempDatabase.CreateAsync();
        var seedOptions = database.Options(enableRetries: true);
        await SeedEmployeeAsync(seedOptions);
        await SeedTrackingAsync(seedOptions);

        var options = database.Options(enableRetries: true);
        var factory = new TestFactory(options);
        var state = new VacationConsolidationStateService(factory, Clock);
        var api = new FakeBukApi();
        api.Feeds[EmployeeId] = [Evidence("2025-12-07", 30m)];
        var sync = new VacationSyncService(factory, api, Options.Create(new BukOptions { CompanyId = 2 }),
            NullLogger<VacationSyncService>.Instance, Clock, consolidationState: state);

        await using (var db = new IbrDbContext(options))
        {
            // Cambio ajeno a la unidad de consolidación en el mismo contexto.
            db.Companies.Add(new Company { CompanyId = 999_999, Name = "Ajeno", IsActive = true });
            var ids = (await db.VacationConsolidationTrackings
                    .Where(row => row.EmployeeId == EmployeeId)
                    .ToListAsync())
                .Select(row => row.Id)
                .ToHashSet();

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                sync.FetchAndPersistConsolidationFeedAsync(db, 1, EmployeeId, null, ids, CancellationToken.None));
        }

        await using var verify = new IbrDbContext(seedOptions);
        Assert.False(await verify.Companies.AnyAsync(row => row.CompanyId == 999_999));
        Assert.Equal(0, await verify.VacationConsolidationEvidences.CountAsync(row => row.EmployeeId == EmployeeId));
    }

    private sealed class FakeBukApi : IBukApiClient
    {
        public Dictionary<int, IReadOnlyList<BukEarnedVacation>> Feeds { get; } = [];

        public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(
            int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult(Feeds.GetValueOrDefault(employeeId, []));

        public Task<IReadOnlyList<BukArea>> GetAreasAsync(int c, CancellationToken t) => Empty<BukArea>();
        public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int c, CancellationToken t) => Empty<BukCargo>();
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int c, CancellationToken t) => Empty<BukEmployee>();
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(int c, string p, CancellationToken t) => Empty<BukEmployee>();
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(int c, string d, CancellationToken t) => Empty<BukEmployee>();
        public Task<BukEmployee?> GetEmployeeAsync(int c, int id, CancellationToken t) => Task.FromResult<BukEmployee?>(null);
        public Task<BukEmployeeLookup> LookupEmployeeAsync(int c, int id, CancellationToken t) =>
            Task.FromResult(new BukEmployeeLookup(BukEmployeeLookupStatus.NotFound));
        public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(
            int c, BukVacationRequestFilter? f, CancellationToken t) => Empty<BukVacationRequest>();
        public Task<BukVacationRequest?> GetRequestedVacationAsync(int c, int id, CancellationToken t) =>
            Task.FromResult<BukVacationRequest?>(null);
        public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int c, CancellationToken t) => Empty<BukCompany>();
        public Task<BukVacationsAvailable?> GetAvailableVacationsAsync(int c, int id, CancellationToken t) =>
            Task.FromResult<BukVacationsAvailable?>(null);
        public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(int c, CancellationToken t) =>
            Empty<BukVacationDefinition>();

        private static Task<IReadOnlyList<T>> Empty<T>() => Task.FromResult<IReadOnlyList<T>>([]);
    }

    private sealed class TempDatabase : IAsyncDisposable
    {
        private readonly string _masterConnection;
        private readonly string _databaseName;
        private readonly string _connectionString;

        private TempDatabase(string masterConnection, string databaseName, string connectionString)
        {
            _masterConnection = masterConnection;
            _databaseName = databaseName;
            _connectionString = connectionString;
        }

        public static async Task<TempDatabase> CreateAsync()
        {
            var configured = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
            var source = new SqlConnectionStringBuilder(configured);
            var sourceDatabase = source.InitialCatalog;
            if (string.IsNullOrWhiteSpace(sourceDatabase)
                || string.Equals(sourceDatabase, "master", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "IBR_SQLSERVER_TEST_CONNECTION debe incluir Database=<base origen> para clonar el esquema.");
            }

            var databaseName = $"ibr_consolidation_retry_{Guid.NewGuid():N}";
            var master = new SqlConnectionStringBuilder(configured) { InitialCatalog = "master" };
            var isolated = new SqlConnectionStringBuilder(configured) { InitialCatalog = databaseName };

            await ExecuteAsync(master.ConnectionString, $"""
                DBCC CLONEDATABASE([{sourceDatabase}], [{databaseName}])
                WITH NO_STATISTICS, NO_QUERYSTORE;
                ALTER DATABASE [{databaseName}] SET READ_WRITE;
                """, 300);
            await ExecuteAsync(isolated.ConnectionString, ConsolidationTablesSql, 120);

            return new TempDatabase(master.ConnectionString, databaseName, isolated.ConnectionString);
        }

        public DbContextOptions<IbrDbContext> Options(
            bool enableRetries,
            IInterceptor? interceptor = null,
            bool useFlakyStrategy = false)
        {
            var builder = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(_connectionString, sql =>
                {
                    if (enableRetries) sql.EnableRetryOnFailure(maxRetryCount: 3);
                });
            if (useFlakyStrategy)
                builder.ReplaceService<IExecutionStrategyFactory, FlakyRetryStrategyFactory>();
            if (interceptor is not null) builder.AddInterceptors(interceptor);
            return builder.Options;
        }

        public async ValueTask DisposeAsync()
        {
            SqlConnection.ClearAllPools();
            await ExecuteAsync(_masterConnection, $"""
                IF DB_ID(N'{_databaseName}') IS NOT NULL
                BEGIN
                    ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                    DROP DATABASE [{_databaseName}];
                END
                """, 120);
        }

        private static async Task ExecuteAsync(string connectionString, string sql, int timeoutSeconds)
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = timeoutSeconds;
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        private const string ConsolidationTablesSql = """
            IF OBJECT_ID(N'dbo.Vacaciones_Consolidacion_Seguimiento', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.Vacaciones_Consolidacion_Seguimiento
                (
                    SeguimientoID bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_VacConsolidacionSeguimiento_Test PRIMARY KEY,
                    EmployeeID int NOT NULL,
                    VinculoLaboralId nvarchar(80) NOT NULL,
                    EarningPeriodId nvarchar(40) NOT NULL,
                    FechaAniversario date NOT NULL,
                    Estado nvarchar(30) NOT NULL,
                    UltimoIntentoEl datetime2 NULL,
                    ProximaConsultaEl datetime2 NULL,
                    NumeroIntentos int NOT NULL CONSTRAINT DF_VacConsolidacionSeguimiento_Intentos_Test DEFAULT (0),
                    CierreID int NULL,
                    ConsolidadoEl date NULL,
                    ConvalidacionPrevistaEl date NULL,
                    ConvalidadoEl date NULL,
                    EvidenciaAceptadaID bigint NULL,
                    UltimaEvidenciaEvaluadaID bigint NULL,
                    CreadoEl datetime2 NOT NULL CONSTRAINT DF_VacConsolidacionSeguimiento_Creado_Test DEFAULT (sysutcdatetime()),
                    ActualizadoEl datetime2 NOT NULL CONSTRAINT DF_VacConsolidacionSeguimiento_Actualizado_Test DEFAULT (sysutcdatetime()),
                    VersionFila rowversion NOT NULL
                );
            END;

            IF OBJECT_ID(N'dbo.Vacaciones_Consolidacion_Evidencia', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.Vacaciones_Consolidacion_Evidencia
                (
                    EvidenciaID bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_VacConsolidacionEvidencia_Test PRIMARY KEY,
                    EmployeeID int NOT NULL,
                    VinculoLaboralId nvarchar(80) NOT NULL,
                    EarningPeriodId nvarchar(40) NOT NULL,
                    IntegrationRunID int NULL,
                    ConsultadoEl datetime2 NOT NULL,
                    ResultadoConsulta nvarchar(30) NOT NULL,
                    RespuestaCompleta bit NOT NULL,
                    EvidenciaNormalizadaJson nvarchar(max) NULL,
                    DiasEfectivosObservados decimal(12,4) NULL,
                    HuellaSha256 char(64) NULL,
                    Evaluacion nvarchar(20) NOT NULL,
                    Detalle nvarchar(1000) NULL,
                    SeguimientoID bigint NULL
                );
            END;
            """;
    }
}
