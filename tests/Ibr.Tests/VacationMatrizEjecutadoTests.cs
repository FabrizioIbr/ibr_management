using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ibr.Tests;

/// <summary>
/// Estados de los bloques de Buk en la Matriz de Planificación (regla definitiva):
/// submitted/pre_approved → "ejecutado" (azul, no resta saldo en C4); approved → "consolidado"
/// (verde); approved ya transcurrido → "gozado" (celeste); plan local → "plan" (azul punteado).
/// </summary>
public sealed class VacationMatrizEjecutadoTests : IAsyncLifetime
{
    // Hoy = 20-nov-2026 · ventana nov-2026 → feb-2027.
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 15, 0, 0, TimeSpan.Zero);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private VacationTeamService _service = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true });
        _db.Employees.AddRange(
            new Employee { EmployeeId = 1, CompanyId = 2, FullName = "Jefa Uno", Email = "jefa@example.test", Status = "activo", BossId = null, HireDate = new DateOnly(2020, 1, 1) },
            new Employee { EmployeeId = 10, CompanyId = 2, FullName = "Erick Estados", Email = "erick@example.test", Status = "activo", BossId = 1, HireDate = new DateOnly(2020, 1, 1) });

        _db.LedgerFinales.AddRange(
            new VacationLedgerFinal
            {
                EmployeeId = 10,
                Period = "2025-2026",
                PeriodStartDate = new DateOnly(2025, 1, 19),
                PeriodEndDate = new DateOnly(2026, 1, 18),
                MaxUseDate = new DateOnly(2027, 1, 18),
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 30m,
                PendingBalance = 2m,
                CalculatedAt = Now.UtcDateTime,
            },
            new VacationLedgerFinal
            {
                EmployeeId = 10,
                Period = "2026-2027",
                PeriodStartDate = new DateOnly(2026, 8, 1),
                PeriodEndDate = new DateOnly(2027, 7, 31),
                MaxUseDate = new DateOnly(2027, 12, 31),
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 30m,
                PendingBalance = 30m,
                TruncatedDays = 25.42m,
                CalculatedAt = Now.UtcDateTime,
            });

        _db.VacationRequests.AddRange(
            Request(501, 10, new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 8), "submitted"),
            Request(502, 10, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5), "pre_approved"),
            Request(503, 10, new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 20), "approved"),
            Request(504, 10, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 10), "approved"),
            Request(35604, 10, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2), "pre_approved"));

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        _service = new VacationTeamService(
            new TestDbContextFactory(options),
            new FakeSettings(),
            new FakeAdminService(),
            new FixedClock(Now),
            new MemoryCache(new MemoryCacheOptions()),
            scopeFactory,
            NullLogger<VacationTeamService>.Instance);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Matriz_pinta_ejecutado_azul_para_solicitadas_y_preaprobadas()
    {
        var matriz = await _service.GetMatrizAsync(1, unrestricted: false);
        var fila = matriz.Rows.Single(row => row.EmployeeId == 10);

        Assert.Equal("ejecutado", BloqueDe(fila, 501).Kind);
        Assert.Equal("ejecutado", BloqueDe(fila, 502).Kind);
        Assert.Equal("consolidado", BloqueDe(fila, 503).Kind);
        Assert.Equal("gozado", BloqueDe(fila, 504).Kind);
    }

    [Fact]
    public async Task Bianco_pre_approved_sin_planificacion_no_cubre_el_faltante()
    {
        var matriz = await _service.GetMatrizAsync(1, unrestricted: false);
        var fila = matriz.Rows.Single(row => row.EmployeeId == 10);

        // La solicitud preaprobada no tiene plan original del aprobador: no aporta cobertura.
        Assert.Equal(0m, fila.BukCoveredDays);
        Assert.Equal(0m, fila.PlanCoveredDays);
        Assert.Equal(2m, fila.RemainingDays);

        var periodo = fila.PeriodsCoverage.Single(item => item.Label == "2025-2026");
        Assert.Equal(0m, periodo.BukCovered);
        Assert.Equal(2m, periodo.Faltante);
        Assert.True(periodo.IsCurrent);

        var trunco = fila.PeriodsCoverage.Single(item => item.Label == "2026-2027");
        Assert.True(trunco.EsTrunco);
        Assert.Equal(new DateOnly(2026, 11, 20), trunco.Start);
    }

    private static VacationMatrizBlockDto BloqueDe(VacationMatrizRowDto fila, int vacationId) =>
        fila.Blocks.Single(block => block.VacationId == vacationId || block.MatchVacationId == vacationId);

    private static VacationRequest Request(
        int id, int employeeId, DateOnly start, DateOnly end, string status) => new()
    {
        VacationId = id,
        EmployeeId = employeeId,
        StartDate = start,
        EndDate = end,
        CalendarDays = end.DayNumber - start.DayNumber + 1,
        WorkingDays = end.DayNumber - start.DayNumber + 1,
        Status = status,
        RequestedAt = Now.UtcDateTime.AddDays(-5),
    };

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

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
