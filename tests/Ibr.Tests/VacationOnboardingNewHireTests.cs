using Ibr.Application.Buk;
using Ibr.Application.Integrations;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class VacationOnboardingNewHireTests
{
    private static readonly DateOnly HireDate = new(2026, 12, 16);
    private static readonly DateOnly Today = new(2026, 12, 17);
    private static readonly DateTime Now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Nuevo_ingreso_con_periodo_correcto_genera_apertura_de_0_08_dias()
    {
        await using var database = await TestDatabase.CreateAsync();
        const int employeeId = 7201;
        await database.AddEmployeeAsync(employeeId, HireDate);

        await using (var db = new IbrDbContext(database.Options))
        {
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
            var service = new VacationMovementService(database.Factory, new AllowAllWriteGuard(), clock);
            var result = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                db, service, employeeId,
                [Earned("2026-12-16", 0.08m, proportional: true)],
                Today, Now);

            Assert.True(result.Onboarded, result.Reason);
            Assert.Equal(VacationEmployeeOnboardingOutcome.AperturaGenerada, result.Outcome);
            Assert.Equal("NuevoIngreso", result.Kind);
            Assert.Null(result.NormalizationDetail);
        }

        await using var verify = new IbrDbContext(database.Options);
        var movement = await verify.VacationMovements.SingleAsync(row => row.EmployeeId == employeeId);
        Assert.Equal(0.08m, movement.Days);
        Assert.Equal("2026-2027", movement.Period);
        Assert.Equal("2026-2027", movement.EarningPeriodId);
        Assert.Equal("BUK:7201:2026-12-16", movement.VinculoLaboralId);
        Assert.Equal("BukOnboarding:8:2026-12-16:True:False", movement.SourceRecordKey);
        Assert.Single(await verify.LedgerFinales.Where(row =>
            row.EmployeeId == employeeId && row.IsCurrent && row.Period == "2026-2027"
            && row.BagType == VacationLedgerCategory.Legales).ToListAsync());
    }

    [Fact]
    public async Task Nuevo_ingreso_con_desfase_de_un_anio_normaliza_evidencia_original_e_es_idempotente()
    {
        await using var database = await TestDatabase.CreateAsync();
        const int employeeId = 7202;
        await database.AddEmployeeAsync(employeeId, HireDate);
        await using (var seed = new IbrDbContext(database.Options))
        {
            seed.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2025, 12, 16),
                PeriodEndDate = new DateOnly(2026, 12, 15),
                EarnedDays = 0.08m,
                IsProportional = true,
                Compensated = false,
                SyncedAt = Now
            });
            await seed.SaveChangesAsync();
        }

        var evidence = new[] { Earned("2025-12-16", 0.08m, proportional: true) };
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await using var db = new IbrDbContext(database.Options);
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
            var service = new VacationMovementService(database.Factory, new AllowAllWriteGuard(), clock);
            var result = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                db, service, employeeId, evidence, Today, Now);

            Assert.True(result.Onboarded, result.Reason);
            Assert.Equal(VacationEmployeeOnboardingOutcome.AperturaGenerada, result.Outcome);
            if (attempt == 0) Assert.Equal("NuevoIngreso", result.Kind);
            Assert.NotNull(result.NormalizationDetail);
            Assert.Contains("2025-12-16", result.NormalizationDetail);
            Assert.Contains("2026-12-16", result.NormalizationDetail);
            Assert.Contains("BUK:7202:2026-12-16", result.NormalizationDetail);
        }

        await using var verify = new IbrDbContext(database.Options);
        var movement = await verify.VacationMovements.SingleAsync(row => row.EmployeeId == employeeId);
        Assert.Equal(0.08m, movement.Days);
        Assert.Equal("2026-2027", movement.Period);
        Assert.Equal("BUK:7202:2026-12-16", movement.VinculoLaboralId);
        Assert.Equal("BukOnboarding:8:2025-12-16:True:False", movement.SourceRecordKey);
        Assert.Equal("BukOnboarding:7202:2026-2027:BukOnboarding:8:2025-12-16:True:False", movement.PostingKey);
        Assert.Equal(1, await verify.LedgerFinales.CountAsync(row =>
            row.EmployeeId == employeeId && row.IsCurrent && row.Period == "2026-2027"
            && row.BagType == VacationLedgerCategory.Legales));
        Assert.Equal(1, await verify.LedgerFinales.CountAsync(row =>
            row.EmployeeId == employeeId && row.IsCurrent && row.Period == "2026-2027"
            && row.BagType == VacationLedgerCategory.LegalesVencidas));
        var original = await verify.PeriodosApiBuk.SingleAsync(row => row.EmployeeId == employeeId);
        Assert.Equal(new DateOnly(2025, 12, 16), original.PeriodStartDate);
        Assert.Equal(0.08m, original.EarnedDays);
    }

    [Fact]
    public async Task Reingreso_con_historial_previo_cerrado_normaliza_solo_el_vinculo_actual()
    {
        await using var database = await TestDatabase.CreateAsync();
        const int employeeId = 7203;
        await database.AddEmployeeAsync(employeeId, HireDate);
        await using (var seed = new IbrDbContext(database.Options))
        {
            seed.EmployeePeriods.Add(new EmployeePeriod
            {
                EmployeeId = employeeId,
                PreviousHireDate = new DateOnly(2026, 9, 17),
                TerminationDate = new DateOnly(2026, 10, 31),
                CompanyID = 2,
                MotivoCese = "Cese anterior",
                CreadoEl = Now
            });
            await seed.SaveChangesAsync();
        }

        await using (var db = new IbrDbContext(database.Options))
        {
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
            var service = new VacationMovementService(database.Factory, new AllowAllWriteGuard(), clock);
            var result = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                db, service, employeeId,
                [Earned("2025-12-16", 0.08m, proportional: true)],
                Today, Now);

            Assert.True(result.Onboarded, result.Reason);
            Assert.Equal(VacationEmployeeOnboardingOutcome.AperturaGenerada, result.Outcome);
            Assert.Equal("Reingreso", result.Kind);
            Assert.Contains("BUK:7203:2026-12-16", result.NormalizationDetail);
        }

        await using var verify = new IbrDbContext(database.Options);
        var movement = await verify.VacationMovements.SingleAsync(row => row.EmployeeId == employeeId);
        Assert.Equal("BUK:7203:2026-12-16", movement.VinculoLaboralId);
        Assert.Equal(0.08m, movement.Days);
    }

    [Fact]
    public async Task Reingreso_con_evidencia_en_vinculo_anterior_no_transfiere_derechos()
    {
        await using var database = await TestDatabase.CreateAsync();
        const int employeeId = 7204;
        await database.AddEmployeeAsync(employeeId, HireDate);
        await using (var seed = new IbrDbContext(database.Options))
        {
            seed.EmployeePeriods.Add(new EmployeePeriod
            {
                EmployeeId = employeeId,
                PreviousHireDate = new DateOnly(2025, 12, 16),
                TerminationDate = new DateOnly(2025, 12, 31),
                CompanyID = 2,
                MotivoCese = "Cese anterior",
                CreadoEl = Now
            });
            await seed.SaveChangesAsync();
        }

        await using (var db = new IbrDbContext(database.Options))
        {
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
            var service = new VacationMovementService(database.Factory, new AllowAllWriteGuard(), clock);
            var result = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                db, service, employeeId,
                [Earned("2025-12-16", 0.08m, proportional: true)],
                Today, Now);

            Assert.False(result.Onboarded);
            Assert.Equal(VacationEmployeeOnboardingOutcome.IncompatibilidadPeriodo, result.Outcome);
            Assert.Contains("v\u00ednculo anterior", result.Reason);
        }

        await using var verify = new IbrDbContext(database.Options);
        Assert.Equal(0, await verify.VacationMovements.CountAsync(row => row.EmployeeId == employeeId));
        Assert.Equal(0, await verify.LedgerFinales.CountAsync(row => row.EmployeeId == employeeId));
    }

    [Fact]
    public async Task Evidencia_incompatible_o_vinculo_abierto_se_bloquea_con_motivo()
    {
        await using var database = await TestDatabase.CreateAsync();
        const int employeeId = 7205;
        await database.AddEmployeeAsync(employeeId, HireDate);
        await using (var seed = new IbrDbContext(database.Options))
        {
            seed.EmployeePeriods.Add(new EmployeePeriod
            {
                EmployeeId = employeeId,
                PreviousHireDate = new DateOnly(2026, 11, 1),
                TerminationDate = null,
                CompanyID = 2,
                MotivoCese = "Abierto",
                CreadoEl = Now
            });
            await seed.SaveChangesAsync();
        }

        await using (var db = new IbrDbContext(database.Options))
        {
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
            var service = new VacationMovementService(database.Factory, new AllowAllWriteGuard(), clock);
            var result = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                db, service, employeeId,
                [Earned("2025-12-16", 0.08m, proportional: true)],
                Today, Now);

            Assert.False(result.Onboarded);
            Assert.Equal(VacationEmployeeOnboardingOutcome.RequiereRevision, result.Outcome);
            Assert.Contains("v\u00ednculo", result.Reason, StringComparison.OrdinalIgnoreCase);
        }

        await using var verify = new IbrDbContext(database.Options);
        Assert.Equal(0, await verify.VacationMovements.CountAsync(row => row.EmployeeId == employeeId));
        Assert.Equal(0, await verify.LedgerFinales.CountAsync(row => row.EmployeeId == employeeId));

        await using var database2 = await TestDatabase.CreateAsync();
        const int employeeId2 = 7206;
        await database2.AddEmployeeAsync(employeeId2, HireDate);
        await using (var db = new IbrDbContext(database2.Options))
        {
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
            var service = new VacationMovementService(database2.Factory, new AllowAllWriteGuard(), clock);
            var result = await VacationEmployeeLedgerOnboarding.ApplyAsync(
                db, service, employeeId2,
                [Earned("2025-12-16", 0.08m, proportional: false)],
                Today, Now);

            Assert.False(result.Onboarded);
            Assert.Equal(VacationEmployeeOnboardingOutcome.IncompatibilidadPeriodo, result.Outcome);
        }
    }

    [Fact]
    public async Task EmployeeId_explicito_tiene_prioridad_sobre_SettingsJson_y_se_registra()
    {
        var fake = new RecordingVacationSyncService();
        var job = new BukVacationEmployeeJob(fake);
        var context = new IntegrationJobContext(
            ConnectionId: 1,
            EndpointId: 2,
            Provider: "Buk",
            Code: "vacation-employee",
            Path: "",
            PageSize: 0,
            SettingsJson: """{"employeeId":19294}""",
            EmployeeId: 26406,
            IntegrationRunId: 208,
            TriggerType: "Manual");

        var explicitResult = await job.RunAsync(context, CancellationToken.None);
        Assert.Equal(26406, fake.LastEmployeeId);
        Assert.Contains("EmployeeID=26406", explicitResult.Notes);
        Assert.Contains(VacationEmployeeOnboardingOutcome.AperturaGenerada, explicitResult.Notes);

        var fallbackContext = context with { EmployeeId = null };
        var fallbackResult = await job.RunAsync(fallbackContext, CancellationToken.None);
        Assert.Equal(19294, fake.LastEmployeeId);
        Assert.Contains("EmployeeID=19294", fallbackResult.Notes);
    }

    [Fact]
    public async Task Sincronizacion_individual_incremental_y_completa_generan_la_misma_apertura()
    {
        var results = new List<(string Mode, string Key, decimal Days, int Movements, int Ledger, bool Normalized)>();
        foreach (var mode in new[] { "individual", "incremental", "complete" })
        {
            await using var database = await TestDatabase.CreateAsync();
            const int employeeId = 7207;
            await database.AddEmployeeAsync(employeeId, HireDate);
            var api = new OnboardingFakeBukApiClient();
            api.Earned[employeeId] = [Earned("2025-12-16", 0.08m, proportional: true)];
            var clock = mode == "incremental"
                ? new FixedClock(new DateTimeOffset(2026, 12, 17, 18, 0, 0, TimeSpan.Zero))
                : new FixedClock(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero));
            var sync = new VacationSyncService(
                database.Factory, api, Options.Create(new BukOptions { CompanyId = 2, MaxDegreeOfParallelism = 1 }),
                NullLogger<VacationSyncService>.Instance, clock);

            VacationSyncResult result;
            if (mode == "individual")
                result = await sync.SyncEmployeeWithRunAsync(1, employeeId, 208, CancellationToken.None);
            else
                result = await sync.SyncWithRunAsync(1, 208, CancellationToken.None);

            Assert.Equal(1, result.OnboardingGenerated);
            Assert.Equal(1, result.OnboardingNormalized);
            await using var verify = new IbrDbContext(database.Options);
            var movement = await verify.VacationMovements.SingleAsync(row => row.EmployeeId == employeeId);
            results.Add((mode, movement.PostingKey ?? "", movement.Days,
                await verify.VacationMovements.CountAsync(row => row.EmployeeId == employeeId),
                await verify.LedgerFinales.CountAsync(row => row.EmployeeId == employeeId && row.IsCurrent),
                result.OnboardingNormalized == 1));
        }

        Assert.Single(results.Select(row => row.Key).Distinct(StringComparer.Ordinal));
        Assert.All(results, row => Assert.Equal(0.08m, row.Days));
        Assert.All(results, row => Assert.Equal(1, row.Movements));
        Assert.All(results, row => Assert.Equal(2, row.Ledger));
        Assert.All(results, row => Assert.True(row.Normalized));
    }

    private static BukEarnedVacation Earned(string periodStart, decimal days, bool proportional) => new()
    {
        VacationDefinitionId = 8,
        PeriodStartDate = periodStart,
        EarnedDays = days,
        Proportional = proportional,
        Compensated = false
    };

    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        public DbContextOptions<IbrDbContext> Options { get; }
        public TestDbContextFactory Factory { get; }

        private TestDatabase(SqliteConnection connection, DbContextOptions<IbrDbContext> options)
        {
            _connection = connection;
            Options = options;
            Factory = new TestDbContextFactory(options);
        }

        public static async Task<TestDatabase> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            connection.CreateFunction("getdate", () => DateTime.UtcNow);
            connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
            await using (var db = new IbrDbContext(options))
            {
                await db.Database.EnsureCreatedAsync();
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
                await db.SaveChangesAsync();
            }
            return new TestDatabase(connection, options);
        }

        public async Task AddEmployeeAsync(int employeeId, DateOnly hireDate)
        {
            await using var db = new IbrDbContext(Options);
            db.Employees.Add(new Employee
            {
                EmployeeId = employeeId,
                CompanyId = 2,
                FullName = $"Colaborador {employeeId}",
                Email = $"{employeeId}@ibr.test",
                Status = "activo",
                HireDate = hireDate
            });
            await db.SaveChangesAsync();
        }

        public ValueTask DisposeAsync() => _connection.DisposeAsync();
    }

    private sealed class RecordingVacationSyncService : IVacationSyncService
    {
        public int? LastEmployeeId { get; private set; }

        public Task<VacationSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VacationSyncResult(0, 0));

        public Task<VacationSyncResult> SyncEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken = default)
        {
            LastEmployeeId = employeeId;
            return Task.FromResult(new VacationSyncResult(0, 0, LedgerUpdated: 1,
                OnboardingGenerated: 1, OnboardingOutcome: VacationEmployeeOnboardingOutcome.AperturaGenerada,
                OnboardingDetail: "Apertura de prueba."));
        }

        public Task<int> SyncDefinitionsAsync(int connectionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }

    private sealed class OnboardingFakeBukApiClient : IBukApiClient
    {
        public Dictionary<int, IReadOnlyList<BukEarnedVacation>> Earned { get; } = [];

        public Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken) => Empty<BukArea>();
        public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken) => Empty<BukCargo>();
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken) => Empty<BukEmployee>();
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(int connectionId, string path, CancellationToken cancellationToken) => Empty<BukEmployee>();
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(int connectionId, string documentNumber, CancellationToken cancellationToken) => Empty<BukEmployee>();
        public Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken) => Task.FromResult<BukEmployee?>(null);
        public Task<BukEmployeeLookup> LookupEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult(new BukEmployeeLookup(BukEmployeeLookupStatus.NotFound));
        public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEarnedVacation>>(
                Earned.TryGetValue(employeeId, out var rows) ? rows : []);
        public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(int connectionId, BukVacationRequestFilter? filter, CancellationToken cancellationToken) => Empty<BukVacationRequest>();
        public Task<BukVacationRequest?> GetRequestedVacationAsync(int connectionId, int vacationId, CancellationToken cancellationToken) => Task.FromResult<BukVacationRequest?>(null);
        public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int connectionId, CancellationToken cancellationToken) => Empty<BukCompany>();
        public Task<BukVacationsAvailable?> GetAvailableVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken) => Task.FromResult<BukVacationsAvailable?>(null);
        public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(int connectionId, CancellationToken cancellationToken) => Empty<BukVacationDefinition>();

        private static Task<IReadOnlyList<T>> Empty<T>() => Task.FromResult<IReadOnlyList<T>>([]);
    }
}
