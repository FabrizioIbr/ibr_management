using System.Data.Common;
using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Communication;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ibr.Tests;

/// <summary>
/// Regresion SQL Server de la incorporacion/adaptacion desde Conciliacion de Planificacion.
/// Con EnableRetryOnFailure activo, la transaccion manual debe ejecutarse dentro de
/// CreateExecutionStrategy y ser idempotente ante confirmaciones ambiguas.
/// </summary>
[Collection("SqlServerIntegration")]
public sealed class VacationConciliationRetryStrategySqlServerTests
{
    private const int BossId = 92001;
    private const int EmployeeId = 92010;
    private const string Vinculo = "BUK:92010:2020-01-01";
    private const string Period = "2026-2027";
    private static readonly DateOnly Start = new(2026, 12, 10);
    private static readonly DateOnly End = new(2026, 12, 11);
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 15, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    public async Task Incorporar_2_dias_flexibles_bajo_retry_strategy_persiste_sin_duplicados()
    {
        await using var database = await TempDatabase.CreateAsync();
        var options = database.Options(enableRetries: true);
        await SeedAsync(options);
        var clock = new FixedClock(Now);
        var (conciliation, team, _) = CreateServices(options, clock, new AllowAllWriteGuard());

        var page = await conciliation.GetAsync(BossId, EmployeeId, unrestricted: false);
        var item = Assert.Single(page!.Items);
        Assert.True(item.CanIncorporate, item.Detalle);
        Assert.Equal(PlanificacionConciliacionClasificacion.SolicitudSinPlanificacion, item.Clasificacion);

        var allocation = await AllocationForAsync(team, item.PlanId, item.VacationId, Start, End);
        var request = new PlanificacionConciliacionResolveRequest(
            BossId, EmployeeId, false, PlanificacionConciliacionDecision.Incorporar,
            item.PlanId, item.VacationId, "Incorporacion de 2 dias flexibles.", allocation);

        var result = await conciliation.ResolveAsync(request);
        Assert.True(result.Succeeded, result.Error);

        await using var verify = new IbrDbContext(options);
        Assert.IsType<SqlServerRetryingExecutionStrategy>(verify.Database.CreateExecutionStrategy());
        Assert.Equal(1, await verify.VacationPlans.CountAsync(row => row.EmployeeId == EmployeeId));
        Assert.Equal(1, await verify.VacationFractionationAttributions.CountAsync(row => row.EmployeeId == EmployeeId));
        Assert.Equal(1, await verify.PlanificacionConciliacionLogs.CountAsync(row => row.EmployeeId == EmployeeId));
        var plan = await verify.VacationPlans.AsNoTracking().SingleAsync(row => row.EmployeeId == EmployeeId);
        Assert.Equal(item.VacationId, plan.SolicitudId);
        Assert.Equal(VacationPlanOrigin.BukIncorporado, plan.Origen);
        Assert.Equal(Start, plan.FechaInicioPropuesta);
        Assert.Equal(End, plan.FechaFinPropuesta);
        Assert.Equal(2m, plan.DiasPropuestos);
        var attribution = await verify.VacationFractionationAttributions.AsNoTracking()
            .SingleAsync(row => row.EmployeeId == EmployeeId);
        Assert.Equal("Flexible", attribution.Block);
        Assert.Equal(2m, attribution.Days);

        var sqlPlans = await verify.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM dbo.Planificacion_Vacaciones WHERE EmployeeID = 92010")
            .SingleAsync();
        var sqlAttributions = await verify.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM dbo.Vacaciones_Fraccionamiento_Atribucion WHERE EmployeeID = 92010")
            .SingleAsync();
        var sqlLogs = await verify.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM dbo.Planificacion_Conciliacion_Log WHERE EmployeeID = 92010")
            .SingleAsync();
        Assert.Equal(1, sqlPlans);
        Assert.Equal(1, sqlAttributions);
        Assert.Equal(1, sqlLogs);

        var replay = await conciliation.ResolveAsync(request);
        Assert.False(replay.Succeeded);

        await using var verifyReplay = new IbrDbContext(options);
        Assert.Equal(1, await verifyReplay.VacationPlans.CountAsync(row => row.EmployeeId == EmployeeId));
        Assert.Equal(1, await verifyReplay.VacationFractionationAttributions.CountAsync(row => row.EmployeeId == EmployeeId));
        Assert.Equal(1, await verifyReplay.PlanificacionConciliacionLogs.CountAsync(row => row.EmployeeId == EmployeeId));
    }

    [SqlServerFact]
    public async Task Incorporar_con_confirmacion_ambigua_reintenta_sin_duplicar()
    {
        await using var database = await TempDatabase.CreateAsync();
        var seedOptions = database.Options(enableRetries: true);
        await SeedAsync(seedOptions);
        var clock = new FixedClock(Now);

        // Estrategia de prueba que reintenta la excepcion marcadora; la transaccion ya confirmo.
        var options = database.Options(enableRetries: true,
            interceptors: [new ThrowAfterCommitInterceptor()],
            useFlakyStrategy: true);
        var (conciliation, team, _) = CreateServices(options, clock, new AllowAllWriteGuard());

        var page = await conciliation.GetAsync(BossId, EmployeeId, unrestricted: false);
        var item = Assert.Single(page!.Items);
        var allocation = await AllocationForAsync(team, item.PlanId, item.VacationId, Start, End);

        var result = await conciliation.ResolveAsync(new PlanificacionConciliacionResolveRequest(
            BossId, EmployeeId, false, PlanificacionConciliacionDecision.Incorporar,
            item.PlanId, item.VacationId, "Reintento tras confirmacion ambigua.", allocation));

        Assert.True(result.Succeeded, result.Error);
        await using var verify = new IbrDbContext(seedOptions);
        Assert.Equal(1, await verify.VacationPlans.CountAsync(row => row.EmployeeId == EmployeeId));
        Assert.Equal(1, await verify.VacationFractionationAttributions.CountAsync(row => row.EmployeeId == EmployeeId));
        Assert.Equal(1, await verify.PlanificacionConciliacionLogs.CountAsync(row => row.EmployeeId == EmployeeId));
    }

    [SqlServerFact]
    public async Task Incorporar_hace_rollback_si_falla_la_atribucion_sin_dejar_parciales()
    {
        await using var database = await TempDatabase.CreateAsync();
        var seedOptions = database.Options(enableRetries: true);
        await SeedAsync(seedOptions);
        var clock = new FixedClock(Now);
        var options = database.Options(enableRetries: true,
            interceptors: [new FailOnSecondSaveChangesInterceptor()]);
        var (conciliation, team, _) = CreateServices(options, clock, new AllowAllWriteGuard());

        var simulation = await team.SimularDisponibilidadAsync(
            BossId, EmployeeId, Start, End, unrestricted: false, excludePlanId: null, excludeVacationId: 5014);
        Assert.NotNull(simulation);
        Assert.True(simulation!.IsCovered, simulation.RejectionReason);
        var allocation = Assert.Single(simulation.Alternatives, alternative => alternative.Legs.Count == 1).Legs;

        await Assert.ThrowsAsync<InvalidOperationException>(() => conciliation.ResolveAsync(
            new PlanificacionConciliacionResolveRequest(
                BossId, EmployeeId, false, PlanificacionConciliacionDecision.Incorporar,
                null, 5014, "Debe revertirse.", allocation)));

        await using var verify = new IbrDbContext(seedOptions);
        Assert.Equal(0, await verify.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM dbo.Planificacion_Vacaciones WHERE EmployeeID = 92010").SingleAsync());
        Assert.Equal(0, await verify.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM dbo.Vacaciones_Fraccionamiento_Atribucion WHERE EmployeeID = 92010").SingleAsync());
        Assert.Equal(0, await verify.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM dbo.Planificacion_Conciliacion_Log WHERE EmployeeID = 92010").SingleAsync());
    }

    [SqlServerFact]
    public async Task Incorporar_con_suplantacion_denegada_no_escribe_parciales()
    {
        await using var database = await TempDatabase.CreateAsync();
        var options = database.Options(enableRetries: true);
        await SeedAsync(options);
        var clock = new FixedClock(Now);
        var (conciliation, _, _) = CreateServices(options, clock, new DenyWriteGuard());

        await Assert.ThrowsAsync<ImpersonationWriteDeniedException>(() => conciliation.ResolveAsync(
            new PlanificacionConciliacionResolveRequest(
                BossId, EmployeeId, false, PlanificacionConciliacionDecision.Incorporar,
                null, 5014, "Suplantacion de solo lectura.", null)));

        await using var verify = new IbrDbContext(options);
        Assert.Equal(0, await verify.VacationPlans.CountAsync(row => row.EmployeeId == EmployeeId));
        Assert.Equal(0, await verify.VacationFractionationAttributions.CountAsync(row => row.EmployeeId == EmployeeId));
        Assert.Equal(0, await verify.PlanificacionConciliacionLogs.CountAsync(row => row.EmployeeId == EmployeeId));
    }

    [SqlServerFact]
    public async Task Adaptar_plan_bajo_retry_strategy_persiste_sin_duplicados()
    {
        await using var database = await TempDatabase.CreateAsync();
        var options = database.Options(enableRetries: true);
        await SeedAsync(options, withLocalPlan: true);
        var clock = new FixedClock(Now);
        var (conciliation, team, _) = CreateServices(options, clock, new AllowAllWriteGuard());

        var page = await conciliation.GetAsync(BossId, EmployeeId, unrestricted: false);
        var item = Assert.Single(page!.Items);
        Assert.Equal(PlanificacionConciliacionClasificacion.Descuadre, item.Clasificacion);
        Assert.True(item.CanAdapt, item.Detalle);
        var allocation = await AllocationForAsync(team, item.PlanId, item.VacationId, Start, End);

        var result = await conciliation.ResolveAsync(new PlanificacionConciliacionResolveRequest(
            BossId, EmployeeId, false, PlanificacionConciliacionDecision.Adaptar,
            item.PlanId, item.VacationId, "Adaptacion bajo reintentos.", allocation));

        Assert.True(result.Succeeded, result.Error);
        await using var verify = new IbrDbContext(options);
        Assert.Equal(1, await verify.VacationPlans.CountAsync(row => row.EmployeeId == EmployeeId));
        Assert.Equal(1, await verify.VacationFractionationAttributions.CountAsync(row => row.EmployeeId == EmployeeId));
        Assert.Equal(1, await verify.PlanificacionConciliacionLogs.CountAsync(row => row.EmployeeId == EmployeeId));
        var plan = await verify.VacationPlans.AsNoTracking().SingleAsync(row => row.EmployeeId == EmployeeId);
        Assert.Equal(5014, plan.SolicitudId);
        Assert.Equal(VacationPlanStatus.Confirmado, plan.Estado);
        Assert.Equal(Start, plan.FechaInicioPropuesta);
        Assert.Equal(End, plan.FechaFinPropuesta);
    }

    private static async Task SeedAsync(DbContextOptions<IbrDbContext> options, bool withLocalPlan = false)
    {
        await using var setup = new IbrDbContext(options);
        await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
        setup.Companies.Add(new Company { CompanyId = 2, Name = "IBR prueba", IsActive = true });
        setup.Employees.AddRange(
            new Employee
            {
                EmployeeId = BossId, CompanyId = 2, FullName = "Jefe Prueba", Email = "jefe@ibr.test",
                DocumentType = "DNI", DocumentNumber = "92001000", HireDate = new DateOnly(2018, 1, 1), Status = "activo"
            },
            new Employee
            {
                EmployeeId = EmployeeId, CompanyId = 2, FullName = "Colaborador Prueba", Email = "colaborador@ibr.test",
                DocumentType = "DNI", DocumentNumber = "92010000", HireDate = new DateOnly(2020, 1, 1),
                Status = "activo", BossId = BossId
            });
        setup.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = EmployeeId,
            Period = Period,
            PeriodStartDate = new DateOnly(2025, 8, 1),
            PeriodEndDate = new DateOnly(2026, 7, 31),
            MaxUseDate = new DateOnly(2028, 7, 31),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            PendingBalance = 30m,
            VinculoLaboralId = Vinculo,
            EarningPeriodId = Period,
            IsCurrent = true,
            CalculatedAt = Now.UtcDateTime
        });
        setup.VacationFractionationPolicies.Add(new VacationFractionationPolicyRecord
        {
            EmployeeId = EmployeeId,
            VinculoLaboralId = Vinculo,
            EarningPeriodId = Period,
            Policy = nameof(VacationFractionationPolicy.FixedFlexible7815),
            PolicyVersion = "test-v1",
            AdoptedAt = Now.UtcDateTime,
            Reason = "Politica de prueba",
            Origin = VacationFractionationPolicyOrigin.Confirmed,
            ResponsibleEmployeeId = BossId,
            ResponsibleEmail = "jefe@ibr.test",
            CreatedAt = Now.UtcDateTime
        });
        setup.VacationRequests.Add(new VacationRequest
        {
            VacationId = 5014,
            EmployeeId = EmployeeId,
            StartDate = Start,
            EndDate = End,
            CalendarDays = 2m,
            WorkingDays = 2m,
            Status = "submitted",
            RequestedAt = Now.UtcDateTime.AddDays(-1),
            RequiereAuditoria = false
        });
        if (withLocalPlan)
        {
            setup.VacationPlans.Add(new VacationPlan
            {
                EmployeeId = EmployeeId,
                FechaInicioPropuesta = Start.AddDays(-1),
                FechaFinPropuesta = End.AddDays(-1),
                DiasPropuestos = 2m,
                Estado = VacationPlanStatus.Pendiente,
                CreatedAt = Now.UtcDateTime,
                UpdatedAt = Now.UtcDateTime
            });
        }
        await setup.SaveChangesAsync();
    }

    private static async Task<IReadOnlyList<VacationPlanningAllocationLeg>> AllocationForAsync(
        VacationTeamService team, int? planId, int? vacationId, DateOnly start, DateOnly end)
    {
        var simulation = await team.SimularDisponibilidadAsync(
            BossId, EmployeeId, start, end, unrestricted: false, excludePlanId: planId, excludeVacationId: vacationId);
        Assert.NotNull(simulation);
        Assert.True(simulation!.IsCovered, simulation.RejectionReason);
        var alternatives = simulation.Alternatives
            .Where(alternative => alternative.Legs.Count == 1)
            .ToList();
        Assert.NotEmpty(alternatives);
        var option = alternatives.First(alternative => alternative.Legs.Sum(leg => leg.Days) == 2m);
        var leg = Assert.Single(option.Legs);
        Assert.Equal(VacationFractionationBlock.Flexible, leg.Block);
        Assert.Equal(2, leg.Days);
        Assert.Equal(2, option.Legs.Sum(item => item.Days));
        return option.Legs;
    }

    private static (VacationConciliationService Conciliation, VacationTeamService Team, VacationFractionationService Fractionation) CreateServices(
        DbContextOptions<IbrDbContext> options, FixedClock clock, IImpersonationWriteGuard guard)
    {
        var factory = new TestFactory(options);
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var policyService = new VacationFractionationPolicyService(factory, guard, clock);
        var attributionReader = new VacationFractionationAttributionReader(factory);
        var fractionation = new VacationFractionationService(factory, clock, null, policyService, attributionReader);
        var attribution = new VacationFractionationAttributionService(factory, guard, clock, fractionation);
        var team = new VacationTeamService(
            factory,
            new FakeSettings(),
            new FakeAdminService(),
            clock,
            new MemoryCache(new MemoryCacheOptions()),
            scopeFactory,
            NullLogger<VacationTeamService>.Instance,
            writeGuard: guard,
            fractionationService: fractionation,
            attributionService: attribution);
        var conciliation = new VacationConciliationService(factory, team, guard, clock);
        return (conciliation, team, fractionation);
    }

    private static string BaseConnectionString() =>
        Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")
        ?? "Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=15";

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync();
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
            var source = new SqlConnectionStringBuilder(BaseConnectionString());
            var database = $"ibr_conciliation_retry_{Guid.NewGuid():N}";
            var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master", Pooling = false };
            var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database, Pooling = false };
            await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
            return new TempDatabase(master.ConnectionString, database, target.ConnectionString);
        }

        public DbContextOptions<IbrDbContext> Options(
            bool enableRetries,
            IEnumerable<IInterceptor>? interceptors = null,
            bool useFlakyStrategy = false)
        {
            var builder = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(_connectionString, sql =>
                {
                    if (enableRetries) sql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(1), null);
                });
            if (useFlakyStrategy)
                builder.ReplaceService<IExecutionStrategyFactory, FlakyRetryStrategyFactory>();
            if (interceptors is not null) builder.AddInterceptors(interceptors);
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
                """);
        }
    }

    private sealed class FailOnSecondSaveChangesInterceptor : SaveChangesInterceptor
    {
        private int _count;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _count) == 2)
                throw new InvalidOperationException("Fallo simulado al persistir la atribucion.");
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

    private sealed class TransientProbeException : Exception;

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

    private sealed class TestFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 30);

        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class FakeAdminService : IVacationAdminService
    {
        public Task<VacationKpisDto> GetKpisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new VacationKpisDto(0, 0, 0, 0));

        public Task<IReadOnlyList<VacationRequestDto>> SearchRequestsAsync(VacationRequestFilterDto filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VacationRequestDto>>([]);

        public Task<IReadOnlyList<EmployeeSearchDto>> SearchEmployeesAsync(string term, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<EmployeeSearchDto>>([]);

        public Task<EmployeeVacationDto?> GetEmployeeVacationsAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<EmployeeVacationDto?>(null);

        public Task<IReadOnlyList<VacationAuditDto>> GetAuditoriaAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VacationAuditDto>>([]);
    }
}
