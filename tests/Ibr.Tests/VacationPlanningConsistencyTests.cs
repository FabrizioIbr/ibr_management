using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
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
/// Casos de aceptación de consistencia funcional bajo política Carry:
/// Por planificar = vencidos + próximos a vencer − cobertura válida, sin truncas ni saldo fuera
/// del horizonte; próximo vencimiento siempre real (nunca una fecha sintética de regularización).
/// </summary>
public sealed class VacationPlanningConsistencyTests : IAsyncLifetime
{
    // Hoy = 10-dic-2026 · crítico hasta 10-mar-2027 · alto hasta 10-jun-2027.
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 15, 0, 0, TimeSpan.FromHours(-5));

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
            Employee(1, "Jefa Uno"),
            Employee(20, "Luis Miguel"),
            Employee(21, "Sidney"),
            Employee(22, "Joselyn"),
            Employee(23, "Solo Truncas"),
            Employee(24, "Con Excedente"));

        // Luis Miguel: 12 vencidos + 9.92 truncas y un período legal con saldo operativo
        // (10.92 − 9.92 = 1) que vence el 11-ago-2027. Las truncas no cuentan como necesidad.
        _db.LedgerFinales.AddRange(
            Ledger(20, "2023-2024", VacationLedgerCategory.LegalesVencidas,
                pending: 12m, expires: new DateOnly(2026, 6, 30)),
            Ledger(20, "2026-2027", VacationLedgerCategory.Legales,
                pending: 10.92m, expires: new DateOnly(2027, 8, 11), truncated: 9.92m));

        // Sidney: 5 vencidos y un período legal con saldo operativo (8.5 − 7.5 = 1) al 01-sep-2027.
        _db.LedgerFinales.AddRange(
            Ledger(21, "2023-2024", VacationLedgerCategory.LegalesVencidas,
                pending: 5m, expires: new DateOnly(2026, 6, 30)),
            Ledger(21, "2026-2027", VacationLedgerCategory.Legales,
                pending: 8.5m, expires: new DateOnly(2027, 9, 1), truncated: 7.5m));

        // Joselyn: 6 vencidos + 7 por vencer el 31-ene-2027 (dentro del horizonte crítico).
        _db.LedgerFinales.AddRange(
            Ledger(22, "2023-2024", VacationLedgerCategory.LegalesVencidas,
                pending: 6m, expires: new DateOnly(2026, 6, 30)),
            Ledger(22, "2026-2027", VacationLedgerCategory.Legales,
                pending: 7m, expires: new DateOnly(2027, 1, 31)));

        // Solo truncas y un período ya consumido: no deben fijar el próximo vencimiento.
        _db.LedgerFinales.AddRange(
            Ledger(23, "2026-2027", VacationLedgerCategory.Legales,
                pending: 4m, expires: new DateOnly(2027, 5, 1), truncated: 4m),
            Ledger(23, "2027-2028", VacationLedgerCategory.Legales,
                pending: 0m, expires: new DateOnly(2027, 2, 1)));

        // Excedente sobre 30: 5 vencidos + 40 normales que vencen en 2029. El excedente no debe
        // borrar la obligación vencida.
        _db.LedgerFinales.AddRange(
            Ledger(24, "2023-2024", VacationLedgerCategory.LegalesVencidas,
                pending: 5m, expires: new DateOnly(2026, 6, 30)),
            Ledger(24, "2026-2027", VacationLedgerCategory.Legales,
                pending: 40m, expires: new DateOnly(2029, 1, 1)));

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
    public async Task Luis_Miguel_excluye_truncas_y_muestra_12_por_planificar()
    {
        var row = await RowAsync(20);

        Assert.Equal(12m, row.DaysVencido);
        Assert.Equal(0m, row.DaysPorVencer);
        Assert.Equal(0m, row.DaysAlerta);
        Assert.Equal(12m, row.NecesidadRiesgo);
        Assert.Equal(12m, row.PorPlanificar);
        Assert.Equal(new DateOnly(2027, 8, 11), row.NextExpiration);
    }

    [Fact]
    public async Task Sidney_muestra_5_por_planificar_y_vencimiento_real_2027_09_01()
    {
        var row = await RowAsync(21);

        Assert.Equal(5m, row.DaysVencido);
        Assert.Equal(0m, row.DaysPorVencer);
        Assert.Equal(5m, row.NecesidadRiesgo);
        Assert.Equal(5m, row.PorPlanificar);
        Assert.Equal(new DateOnly(2027, 9, 1), row.NextExpiration);
    }

    [Fact]
    public async Task Joselyn_desglosa_6_vencidos_y_7_por_vencer()
    {
        var row = await RowAsync(22);

        Assert.Equal(6m, row.DiasVencidosNecesidad);
        Assert.Equal(7m, row.DiasProximosVencerNecesidad);
        Assert.Equal(13m, row.NecesidadRiesgo);
        Assert.Equal(13m, row.PorPlanificar);
        Assert.Equal(new DateOnly(2027, 1, 31), row.NextExpiration);
    }

    [Fact]
    public async Task Plan_de_7_dias_bajo_Carry_consume_primero_los_vencidos()
    {
        var contexto = await _service.GetPlanContextAsync(1, 22, unrestricted: false);
        Assert.NotNull(contexto);

        var consumo = VacationPlanFifo.Project(contexto!, 7m);
        Assert.Equal(6m, consumo.Single(item => item.Kind == "vencidas").Days);
        Assert.Equal(1m, consumo.Single(item => item.Kind == "por_vencer").Days);

        var row = await RowAsync(22);
        Assert.Equal(6m, row.PorPlanificar - 7m);
    }

    [Fact]
    public async Task Proximo_vencimiento_no_usa_la_fecha_de_regularizacion()
    {
        // Luis arrastra deuda vencida: la fila se imputa "hoy" solo para el semáforo.
        var luis = await RowAsync(20);
        Assert.NotEqual(Now.Date, luis.NextExpiration?.ToDateTime(TimeOnly.MinValue));
        Assert.Equal(new DateOnly(2027, 8, 11), luis.NextExpiration);

        // El modal mensual marca la deuda histórica y no la presenta como vencimiento real.
        var currentMonth = luis.MonthlyRisks[0];
        Assert.True(currentMonth.HistoricalDays > 0m);
        var detail = Assert.Single(currentMonth.RiskDetails);
        Assert.True(detail.HasHistorical);
        Assert.Contains(detail.Tranches, tranche => tranche.IsHistorical);
    }

    [Fact]
    public async Task Proximo_vencimiento_excluye_truncas_y_periodos_consumidos()
    {
        var row = await RowAsync(23);

        Assert.Equal(0m, row.DaysVencido);
        Assert.Equal(0m, row.DaysPorVencer);
        Assert.Equal(0m, row.DaysAlerta);
        Assert.Equal(0m, row.PorPlanificar);
        Assert.Null(row.NextExpiration);
    }

    [Fact]
    public async Task Excedente_sobre_30_no_elimina_obligaciones_vencidas_o_por_vencer()
    {
        var row = await RowAsync(24);

        // 5 vencidos + 40 disponibles fuera del horizonte. El exceso (15) no borra los 5 vencidos.
        Assert.Equal(5m, row.DaysVencido);
        Assert.Equal(0m, row.DaysPorVencer);
        Assert.Equal(0m, row.DaysAlerta);
        Assert.Equal(5m, row.PorPlanificar);
        Assert.True(row.DiasExcedidos > 0m);
        Assert.Equal(new DateOnly(2029, 1, 1), row.NextExpiration);
    }

    [Fact]
    public void VacationNeedRules_y_Indicadores_V2_suman_los_mismos_acumulados_en_la_necesidad()
    {
        // Vista gerencial (matriz): 2 vencidos + 3 acumulados + 5 por vencer = 10.
        var managerialNeed = VacationNeedRules.Gross(
            expiredDays: 2m, accumulatedDays: 3m, criticalDays: 5m, alertDays: 0m);

        // Vista operativa (Indicadores V2): acumulados y vencidos entran al riesgo según su fecha;
        // el consumo FIFO los agota antes que los vencimientos futuros.
        var entry = IndicatorFunnelCalculator.Compute(new FunnelInput(
            new YearMonth(2027, 1),
            new DateOnly(2026, 12, 15),
            [
                new FifoSlice(2m, new DateOnly(2026, 12, 1), AlwaysRisk: true, IgnoreExpirationCutoff: true),
                new FifoSlice(3m, new DateOnly(2027, 1, 31), AlwaysRisk: true, IgnoreExpirationCutoff: true),
                new FifoSlice(5m, new DateOnly(2027, 2, 28))
            ],
            [],
            [],
            HorizonMonths: 3));

        Assert.Equal(10m, managerialNeed);
        Assert.Equal(10m, entry.Necesario);
        Assert.Equal(2m, entry.NecesarioVencido);
        Assert.Equal(8m, entry.NecesarioPorVencer);

        var fifo = FifoPool.Create([
            new FifoSlice(3m, new DateOnly(2027, 1, 31)),
            new FifoSlice(5m, new DateOnly(2027, 2, 28))
        ]).Allocate(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 4));

        Assert.Equal(3m, fifo.ByExpirationMonth[new YearMonth(2027, 1)]);
        Assert.Equal(1m, fifo.ByExpirationMonth[new YearMonth(2027, 2)]);
    }

    private async Task<VacationMatrizRowDto> RowAsync(int employeeId)
    {
        var matriz = await _service.GetMatrizAsync(1, unrestricted: false, horizonMonths: 4);
        return matriz.Rows.Single(row => row.EmployeeId == employeeId);
    }

    private static Employee Employee(int id, string name) => new()
    {
        EmployeeId = id,
        CompanyId = 2,
        FullName = name,
        Email = $"user{id}@example.test",
        Status = "activo",
        BossId = id == 1 ? null : 1,
        HireDate = new DateOnly(2020, 1, 1),
    };

    private static VacationLedgerFinal Ledger(
        int employeeId,
        string period,
        string bagType,
        decimal pending,
        DateOnly? expires,
        decimal truncated = 0m) => new()
        {
            EmployeeId = employeeId,
            Period = period,
            BagType = bagType,
            EarnedDays = 30m,
            PendingBalance = pending,
            TruncatedDays = truncated,
            MaxUseDate = expires,
            PeriodStartDate = new DateOnly(2026, 8, 1),
            PeriodEndDate = new DateOnly(2027, 7, 31),
            CalculatedAt = Now.UtcDateTime,
        };

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(180, 90);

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
