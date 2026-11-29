using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

/// <summary>
/// Estrategia del cron de vacaciones: ApiBuk solo refresca truncas y compras sin vencer
/// (el historial completo lo trae el escaneo manual) y, después de ApiBuk, el C4 del periodo
/// actual recibe Truncas/Compensadas con el Saldo recalculado por la fórmula obligatoria.
/// </summary>
public sealed class VacationSyncServiceTests : IAsyncLifetime
{
    // 2026-11-19: la compensación con vencimiento 2026-05-01 ya venció; la de 2027-07-31 sigue vigente.
    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 11, 19, 17, 0, 0, TimeSpan.Zero));

    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private FakeBukApiClient _client = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        // Las pruebas que insertan solicitudes/planes necesitan las funciones de SQL Server que
        // usan los valores por defecto de las configuraciones EF ((getdate())).
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .Options;

        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", CreatedAt = DateTime.Now, UpdatedAt = DateTime.Now });
        db.Employees.Add(new Employee
        {
            EmployeeId = 6887,
            CompanyId = 2,
            FullName = "Erick Raul Escalante Villarreal",
            Email = "erick@example.test",
            Status = "activo",
            LastSyncAt = DateTime.Now,
        });

        // C4: espejo del Excel con el descuadre conocido (Truncas 0/26.5 vs Saldo 27.5).
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 6887,
            Period = "2026-2027",
            PeriodStartDate = new DateOnly(2026, 8, 1),
            PeriodEndDate = new DateOnly(2027, 7, 31),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 0m,
            TakenDays = 0m,
            TruncatedDays = 0m,
            PendingBalance = 27.5m,
            CalculatedAt = DateTime.UtcNow,
        });

        // ApiBuk ya cargada por un escaneo manual anterior: un devengo regular histórico y una
        // compensación que hoy ya venció.
        db.PeriodosApiBuk.AddRange(
            new VacationApiBuk
            {
                EmployeeId = 6887,
                VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2024, 8, 1),
                EarnedDays = 30m,
                SyncedAt = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc),
            },
            new VacationApiBuk
            {
                EmployeeId = 6887,
                VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2025, 8, 1),
                EarnedDays = 5m,
                Compensated = true,
                ExpirationDate = new DateOnly(2026, 5, 1),
                SyncedAt = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc),
            });
        await db.SaveChangesAsync();

        _client = new FakeBukApiClient();
        _client.Active.Add(new BukEmployee { Id = 6887, FullName = "Erick Raul Escalante Villarreal" });
        _client.Earned =
        [
            Earned(8, "2024-08-01", 30m),
            Earned(8, "2025-08-01", 5m, compensated: true, expiration: "2026-05-01"),
            Earned(8, "2026-08-01", 3m, compensated: true, expiration: "2027-07-31"),
            Earned(8, "2026-08-01", 26.5m, proportional: true),
        ];
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task SyncAsync_only_refreshes_current_truncas_without_touching_history()
    {
        await CreateService().SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var rows = await db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887)
            .OrderBy(row => row.PeriodStartDate)
            .ToListAsync();

        // El historial regular y la compensación antigua se conservan intactos.
        var regular = Assert.Single(rows, row => !row.IsProportional && !row.Compensated);
        Assert.Equal(new DateOnly(2024, 8, 1), regular.PeriodStartDate);

        var compensada = Assert.Single(rows, row => row.Compensated);
        Assert.Equal(new DateOnly(2025, 8, 1), compensada.PeriodStartDate);
        Assert.Equal(5m, compensada.EarnedDays);

        // La trunca actual entra con el valor de la API.
        var trunca = Assert.Single(rows, row => row.IsProportional);
        Assert.Equal(26.5m, trunca.EarnedDays);
    }

    [Fact]
    public async Task SyncAsync_refreshes_current_truncas_and_recalculates_saldo()
    {
        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(1, result.LedgerUpdated);

        await using var db = new IbrDbContext(_options);
        var legales = await db.LedgerFinales.SingleAsync(row => row.EmployeeId == 6887);
        Assert.Equal(26.5m, legales.TruncatedDays);
        // Las compensadas no las toca el cron: las gestiona el asistente de importación.
        Assert.Equal(0m, legales.CompensatedDays);

        // Saldo = (0 - 0 - 0 - 0) + 26.5 = 26.5. Nunca el 27.5 heredado del Excel.
        Assert.Equal(26.5m, legales.PendingBalance);

        Assert.False(await db.VacationMovements.AnyAsync(movement =>
            movement.EmployeeId == 6887
            && movement.Type == VacationMovementType.Truncas
            && movement.Bag == VacationMovementBag.Truncas));
    }
    [Fact]
    public async Task SyncEmployeeAsync_keeps_the_full_history_scan_without_cron_optimization()
    {
        var result = await CreateService().SyncEmployeeAsync(connectionId: 1, employeeId: 6887);

        await using var db = new IbrDbContext(_options);
        var rows = await db.PeriodosApiBuk.Where(row => row.EmployeeId == 6887).ToListAsync();

        // El escaneo manual espeja TODO el feed, incluidos vencidos y regulares antiguos.
        Assert.Equal(4, rows.Count);
        Assert.Contains(rows, row => row.Compensated && row.PeriodStartDate == new DateOnly(2025, 8, 1));

        var legales = await db.LedgerFinales.SingleAsync(row => row.EmployeeId == 6887);
        Assert.Equal(26.5m, legales.TruncatedDays);
        Assert.Equal(23.5m, legales.PendingBalance);
        Assert.Equal(1, result.LedgerUpdated);
    }

    [Fact]
    public async Task SyncAsync_auto_concilia_solicitudes_nuevas_de_buk_en_planificacion()
    {
        _client.Requests.Add(new BukVacationRequest
        {
            Id = 5001,
            EmployeeId = 6887,
            StartDate = "2026-12-07",
            EndDate = "2026-12-11",
            CalendarDays = 5m,
            WorkingDays = 5m,
            Status = "submitted",
        });

        await CreateService().SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var request = await db.VacationRequests.SingleAsync(candidate => candidate.EmployeeId == 6887);
        Assert.Equal(5001, request.VacationId);
        Assert.NotEqual(true, request.RequiereAuditoria);
        var plan = Assert.Single(await db.VacationPlans.Where(candidate => candidate.EmployeeId == 6887).ToListAsync());

        // La solicitud entra directa en verde: sin pasar por el estado azul de "Pendiente".
        Assert.Equal(VacationPlanStatus.Confirmado, plan.Estado);
        Assert.Equal(new DateOnly(2026, 12, 7), plan.FechaInicioPropuesta);
        Assert.Equal(new DateOnly(2026, 12, 11), plan.FechaFinPropuesta);
        Assert.Equal(5m, plan.DiasPropuestos);
    }

    [Fact]
    public async Task SyncAsync_deletes_the_plan_when_a_pending_request_disappears_from_buk()
    {
        _client.Requests.Add(new BukVacationRequest
        {
            Id = 5101,
            EmployeeId = 6887,
            StartDate = "2026-12-07",
            EndDate = "2026-12-11",
            CalendarDays = 5m,
            WorkingDays = 5m,
            Status = "submitted",
        });
        _client.Requests.Add(new BukVacationRequest
        {
            Id = 5102,
            EmployeeId = 6887,
            StartDate = "2026-12-21",
            EndDate = "2026-12-24",
            CalendarDays = 4m,
            WorkingDays = 4m,
            Status = "pre_approved",
        });

        await CreateService().SyncAsync(connectionId: 1);

        await using (var first = new IbrDbContext(_options))
        {
            Assert.Equal(2, await first.VacationPlans.CountAsync(plan => plan.EmployeeId == 6887));
        }

        _client.Requests.RemoveAll(request => request.Id == 5101);
        await CreateService().SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var deleted = await db.VacationRequests.SingleAsync(request => request.VacationId == 5101);
        Assert.True(deleted.RequiereAuditoria);
        Assert.NotNull(deleted.FechaDeteccionAnulacion);

        var remainingPlan = Assert.Single(await db.VacationPlans
            .Where(plan => plan.EmployeeId == 6887)
            .ToListAsync());
        Assert.Equal(new DateOnly(2026, 12, 21), remainingPlan.FechaInicioPropuesta);
        Assert.Equal(new DateOnly(2026, 12, 24), remainingPlan.FechaFinPropuesta);
    }

    [Fact]
    public async Task SyncAsync_ignores_requests_and_ledger_before_the_published_cutoff()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.StgLotes.Add(new VacationStgLote
            {
                FechaCorte = new DateOnly(2026, 11, 1),
                NombreArchivo = "data_master.xlsx",
                HashArchivo = "HASH",
                ImportadoPor = "tester",
                Estado = VacationStgLoteEstado.Publicado,
                ImportadoEl = DateTime.UtcNow,
            });
            await seed.SaveChangesAsync();
        }

        _client.Requests.Add(new BukVacationRequest
        {
            Id = 6000, EmployeeId = 6887, StartDate = "2026-10-01", EndDate = "2026-10-02",
            CalendarDays = 2m, WorkingDays = 2m, Status = "submitted",
        });
        _client.Requests.Add(new BukVacationRequest
        {
            Id = 6001, EmployeeId = 6887, StartDate = "2026-12-07", EndDate = "2026-12-08",
            CalendarDays = 2m, WorkingDays = 2m, Status = "submitted",
        });

        var result = await CreateService().SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var requests = await db.VacationRequests.Where(request => request.EmployeeId == 6887).ToListAsync();
        Assert.DoesNotContain(requests, request => request.VacationId == 6000);
        Assert.Contains(requests, request => request.VacationId == 6001);

        // El ledger sembrado (2026-08-01) es anterior al corte: no se toca.
        Assert.Equal(0, result.LedgerUpdated);
        var legales = await db.LedgerFinales.SingleAsync(row => row.EmployeeId == 6887);
        Assert.Equal(0m, legales.TruncatedDays);
    }

    [Fact]
    public async Task SyncAsync_creates_the_ledger_row_for_a_new_hire_without_truncas()
    {
        const int newHireId = 7001;
        var hireDate = new DateOnly(2026, 11, 19);

        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = newHireId,
                CompanyId = 2,
                FullName = "Nuevo Ingreso",
                Email = "nuevo@example.test",
                Status = "activo",
                HireDate = hireDate,
                LastSyncAt = DateTime.Now,
            });
            await seed.SaveChangesAsync();
        }

        _client.Active.Clear();
        _client.Active.Add(new BukEmployee { Id = newHireId, FullName = "Nuevo Ingreso" });
        _client.Earned = [];

        await CreateService().SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var rows = await db.LedgerFinales
            .Where(candidate => candidate.EmployeeId == newHireId)
            .ToListAsync();

        // Un ingreso nuevo estrena las DOS filas del periodo para que Buk escriba sus truncas.
        Assert.Equal(2, rows.Count);
        var legales = Assert.Single(rows, row => row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(hireDate, legales.PeriodStartDate);
        Assert.Equal(0m, legales.TruncatedDays);
        var vencidas = Assert.Single(rows, row => row.BagType == VacationLedgerCategory.LegalesVencidas);
        Assert.Equal(hireDate, vencidas.PeriodStartDate);
    }

    [Fact]
    public async Task SyncAsync_writes_first_truncas_on_the_hire_period_without_duplicating_rows()
    {
        const int newHireId = 7002;
        var hireDate = new DateOnly(2026, 11, 19);

        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = newHireId,
                CompanyId = 2,
                FullName = "Nuevo Con Trunca",
                Email = "nuevo.trunca@example.test",
                Status = "activo",
                HireDate = hireDate,
                LastSyncAt = DateTime.Now,
            });
            await seed.SaveChangesAsync();
        }

        _client.Active.Clear();
        _client.Active.Add(new BukEmployee { Id = newHireId, FullName = "Nuevo Con Trunca" });
        _client.Earned = [Earned(8, "2026-11-19", 2.5m, proportional: true)];

        await CreateService().SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var rows = await db.LedgerFinales
            .Where(candidate => candidate.EmployeeId == newHireId)
            .ToListAsync();

        Assert.Equal(2, rows.Count);
        var legales = Assert.Single(rows, row => row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(2.5m, legales.TruncatedDays);
        Assert.Equal(2.5m, legales.PendingBalance);
        Assert.Single(rows, row => row.BagType == VacationLedgerCategory.LegalesVencidas);
    }

    private VacationSyncService CreateService() => new(
        new TestDbContextFactory(_options),
        _client,
        Options.Create(new BukOptions { CompanyId = 2 }),
        NullLogger<VacationSyncService>.Instance,
        Clock);

    private static BukEarnedVacation Earned(
        int definitionId,
        string periodStart,
        decimal days,
        bool proportional = false,
        bool compensated = false,
        string? expiration = null) => new()
        {
            VacationDefinitionId = definitionId,
            PeriodStartDate = periodStart,
            EarnedDays = days,
            Proportional = proportional ? true : null,
            Compensated = compensated ? true : null,
            ExpirationDate = expiration,
        };

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class FakeBukApiClient : IBukApiClient
    {
        public List<BukEmployee> Active { get; } = [];

        public List<BukEarnedVacation> Earned { get; set; } = [];

    public List<BukVacationRequest> Requests { get; set; } = [];

        public Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukArea>>([]);

        public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukCargo>>([]);

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEmployee>>(Active);

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(
            int connectionId, string path, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEmployee>>(Active);

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(
            int connectionId, string documentNumber, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEmployee>>(
                Active.Where(employee => employee.DocumentNumber == documentNumber).ToList());

        public Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult(Active.SingleOrDefault(employee => employee.Id == employeeId));

        public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(
            int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEarnedVacation>>(Earned);

        public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(
            int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukVacationRequest>>(Requests);

        public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukCompany>>([]);

        public Task<BukVacationsAvailable?> GetAvailableVacationsAsync(
            int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult<BukVacationsAvailable?>(null);

        public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(
            int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukVacationDefinition>>([]);
    }
}

