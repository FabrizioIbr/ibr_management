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
/// Opción A: desglose FIFO de las cuatro bolsas (Vencida → Acumulada → Disponible → Adelantada)
/// que <c>PlanificarAsync</c> guarda en <c>Planificacion_Vacaciones.DesgloseBolsas</c> como JSON
/// <c>[{"Tipo":"Vencida","Dias":4},{"Tipo":"Disponible","Dias":3}]</c>, y que el conciliador
/// auto-repara cuando falta o no cuadra con los días propuestos.
/// </summary>
public sealed class VacationPlanDesgloseBolsasTests : IAsyncLifetime
{
    // Hoy = 20-nov-2026.
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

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
            Employee(10, "Erick Vencidas y Normales"),
            Employee(11, "Sofi Primer Año"),
            Employee(12, "Pablo Convenio"),
            Employee(20, "Nora Conciliada"));

        // 10: 4 vencidas sin convenio + 3 legales disponibles (el caso del negocio: pide 7 días).
        _db.LedgerFinales.Add(Ledger(10, "2023-2024", VacationLedgerCategory.LegalesVencidas,
            ganadas: 4m, pending: 4m));
        _db.LedgerFinales.Add(Ledger(10, "2026-2027", VacationLedgerCategory.Legales,
            ganadas: 30m, pending: 3m));

        // 11: primer año (Ganadas = 0): sus 2 días pendientes son bolsa Adelantada.
        _db.LedgerFinales.Add(Ledger(11, "2026-2027", VacationLedgerCategory.Legales,
            ganadas: 0m, pending: 2m));

        // 12: 5 vencidas de las que 3 fueron rescatadas por convenio → 2 Vencida + 3 Acumulada.
        _db.LedgerFinales.Add(Ledger(12, "2023-2024", VacationLedgerCategory.LegalesVencidas,
            ganadas: 5m, pending: 5m, accumulated: 3m));
        _db.LedgerFinales.Add(Ledger(12, "2026-2027", VacationLedgerCategory.Legales,
            ganadas: 30m, pending: 4m));

        // 20: 10 disponibles; se le auto-conciliará una solicitud de 5 días.
        _db.LedgerFinales.Add(Ledger(20, "2026-2027", VacationLedgerCategory.Legales,
            ganadas: 30m, pending: 10m));
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 700,
            EmployeeId = 20,
            StartDate = new DateOnly(2026, 12, 1),
            EndDate = new DateOnly(2026, 12, 5),
            CalendarDays = 5m,
            WorkingDays = 5m,
            Status = "approved",
        });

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
    public void CuatroVencidasMasTresDisponibles_json_del_negocio()
    {
        var saldo = new VacationBagBalance(Vencida: 4m, Acumulada: 0m, Disponible: 3m, Adelantada: 0m);

        Assert.Equal(
            """[{"Tipo":"Vencida","Dias":4},{"Tipo":"Disponible","Dias":3}]""",
            VacationBagFifo.BreakdownJson(7m, saldo));
    }

    [Fact]
    public void FromLedger_clasifica_las_cuatro_bolsas_y_purga_el_convenio()
    {
        var vencidasSinConvenio = Ledger(99, "2023-2024", VacationLedgerCategory.LegalesVencidas,
            ganadas: 4m, pending: 4m);
        var conConvenio = Ledger(99, "2023-2024b", VacationLedgerCategory.LegalesVencidas,
            ganadas: 5m, pending: 5m, accumulated: 3m);
        var normales = Ledger(99, "2026-2027", VacationLedgerCategory.Legales,
            ganadas: 30m, pending: 3m);
        var primerAnio = Ledger(99, "2026-2027b", VacationLedgerCategory.Legales,
            ganadas: 0m, pending: 2m);

        var saldo = VacationBagFifo.FromLedger([vencidasSinConvenio, conConvenio, normales, primerAnio]);

        // Vencida = saldos vencidos menos lo rescatado (4 + (5−3) = 6); Acumulada = 3 del convenio.
        Assert.Equal(6m, saldo.Vencida);
        Assert.Equal(3m, saldo.Acumulada);
        Assert.Equal(3m, saldo.Disponible);
        Assert.Equal(2m, saldo.Adelantada);
    }

    [Fact]
    public void FromLedger_recorta_acumuladas_al_saldo_y_trim_los_ceros()
    {
        var saldo = VacationBagFifo.FromLedger([
            Ledger(99, "2023-2024", VacationLedgerCategory.LegalesVencidas, ganadas: 0m, pending: 2m, accumulated: 6m),
            Ledger(99, "2026-2027", VacationLedgerCategory.Legales, ganadas: 30m, pending: 27.00m),
        ]);

        Assert.Equal(0m, saldo.Vencida);
        Assert.Equal(2m, saldo.Acumulada);
        Assert.Equal(27m, saldo.Disponible);

        // 27.00 sale sin ceros: {"Dias":27}; un parcial queda como 2.5.
        Assert.Equal(
            """[{"Tipo":"Disponible","Dias":27}]""",
            VacationBagFifo.BreakdownJson(27m, new VacationBagBalance(0m, 0m, 27.00m, 0m)));
        Assert.Equal(
            """[{"Tipo":"Disponible","Dias":2.5}]""",
            VacationBagFifo.BreakdownJson(2.50m, new VacationBagBalance(0m, 0m, 2.50m, 0m)));
    }

    [Fact]
    public void Pool_secuencial_no_reutiliza_bolsas_agotadas()
    {
        var pool = new VacationBagPool(new VacationBagBalance(4m, 2m, 3m, 1m));

        var primera = VacationBagFifo.ToJson(pool.Take(6m));
        var segunda = VacationBagFifo.ToJson(pool.Take(4m));

        // 6 → 4 Vencida + 2 Acumulada; 4 → 3 Disponible + 1 Adelantada (nada se repite).
        Assert.Equal(
            """[{"Tipo":"Vencida","Dias":4},{"Tipo":"Acumulada","Dias":2}]""",
            primera);
        Assert.Equal(
            """[{"Tipo":"Disponible","Dias":3},{"Tipo":"Adelantada","Dias":1}]""",
            segunda);
        Assert.Equal(0m, pool.Remaining);
    }

    [Fact]
    public void Excedente_del_saldo_se_marca_como_sin_saldo()
    {
        var json = VacationBagFifo.BreakdownJson(9m, new VacationBagBalance(4m, 0m, 3m, 0m));

        Assert.Equal(
            """[{"Tipo":"Vencida","Dias":4},{"Tipo":"Disponible","Dias":3},{"Tipo":"SinSaldo","Dias":2}]""",
            json);
        Assert.Equal(9m, VacationBagFifo.Parse(json).Sum(item => item.Dias));
    }

    [Fact]
    public async Task PlanificarAsync_guarda_el_desglose_cuatro_vencidas_tres_disponibles()
    {
        var resultado = await _service.PlanificarAsync(
            1, 10, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 7),
            unrestricted: false, "Prueba Opción A", "jefa@example.test");

        Assert.True(resultado.Succeeded);
        var plan = await _db.VacationPlans.AsNoTracking().SingleAsync(p => p.Id == resultado.PlanId);
        Assert.Equal(
            """[{"Tipo":"Vencida","Dias":4},{"Tipo":"Disponible","Dias":3}]""",
            plan.DesgloseBolsas);
    }

    [Fact]
    public async Task PlanificarAsync_consume_adelantadas_en_un_primer_anio()
    {
        var resultado = await _service.PlanificarAsync(
            1, 11, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2),
            unrestricted: false, null, null);

        Assert.True(resultado.Succeeded);
        var plan = await _db.VacationPlans.AsNoTracking().SingleAsync(p => p.Id == resultado.PlanId);
        Assert.Equal("""[{"Tipo":"Adelantada","Dias":2}]""", plan.DesgloseBolsas);
    }

    [Fact]
    public async Task Conciliador_rellena_el_desglose_de_los_planes_auto_creados()
    {
        var resultado = await VacationPlanReconciler.ReconcileAsync(_db, [20], new FixedClock(Now));

        Assert.Equal(1, resultado.Created);
        var plan = await _db.VacationPlans.AsNoTracking().SingleAsync(p => p.EmployeeId == 20);
        Assert.Equal(VacationPlanStatus.Confirmado, plan.Estado);
        Assert.Equal("""[{"Tipo":"Disponible","Dias":5}]""", plan.DesgloseBolsas);
    }

    [Fact]
    public async Task Conciliador_recalcula_la_cadena_cuando_un_desglose_no_cuadra()
    {
        // Plan antiguo sin desglose + plan con desglose incompleto: la cadena se reparte el saldo.
        _db.Employees.Add(Employee(30, "Cadena Rota"));
        _db.LedgerFinales.Add(Ledger(30, "2023-2024", VacationLedgerCategory.LegalesVencidas,
            ganadas: 4m, pending: 4m));
        _db.LedgerFinales.Add(Ledger(30, "2026-2027", VacationLedgerCategory.Legales,
            ganadas: 30m, pending: 6m));
        _db.VacationPlans.Add(new VacationPlan
        {
            EmployeeId = 30,
            FechaInicioPropuesta = new DateOnly(2026, 12, 1),
            FechaFinPropuesta = new DateOnly(2026, 12, 4),
            DiasPropuestos = 4m,
            Estado = VacationPlanStatus.Pendiente,
            CreatedAt = Now.UtcDateTime,
        });
        _db.VacationPlans.Add(new VacationPlan
        {
            EmployeeId = 30,
            FechaInicioPropuesta = new DateOnly(2027, 1, 1),
            FechaFinPropuesta = new DateOnly(2027, 1, 9),
            DiasPropuestos = 9m,
            Estado = VacationPlanStatus.Pendiente,
            DesgloseBolsas = """[{"Tipo":"Disponible","Dias":9}]""",
            CreatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();

        await VacationPlanReconciler.ReconcileAsync(_db, [30], new FixedClock(Now));

        var planes = await _db.VacationPlans.AsNoTracking()
            .Where(p => p.EmployeeId == 30)
            .OrderBy(p => p.FechaInicioPropuesta)
            .ToListAsync();

        Assert.Equal(
            """[{"Tipo":"Vencida","Dias":4}]""",
            planes[0].DesgloseBolsas);
        Assert.Equal(
            """[{"Tipo":"Disponible","Dias":6},{"Tipo":"SinSaldo","Dias":3}]""",
            planes[1].DesgloseBolsas);
    }

    [Fact]
    public async Task Conciliador_no_borra_un_plan_anterior_cuando_queda_otro_posterior()
    {
        _db.Employees.Add(Employee(40, "Cadena Protegida"));
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 900,
            EmployeeId = 40,
            StartDate = new DateOnly(2026, 12, 1),
            EndDate = new DateOnly(2026, 12, 7),
            CalendarDays = 7m,
            WorkingDays = 7m,
            Status = "approved",
            RequiereAuditoria = true
        });
        _db.VacationPlans.AddRange(
            new VacationPlan
            {
                EmployeeId = 40,
                FechaInicioPropuesta = new DateOnly(2026, 12, 1),
                FechaFinPropuesta = new DateOnly(2026, 12, 7),
                DiasPropuestos = 7m,
                Estado = VacationPlanStatus.Pendiente,
                CreatedAt = Now.UtcDateTime,
            },
            new VacationPlan
            {
                EmployeeId = 40,
                FechaInicioPropuesta = new DateOnly(2027, 1, 10),
                FechaFinPropuesta = new DateOnly(2027, 1, 17),
                DiasPropuestos = 8m,
                Estado = VacationPlanStatus.Pendiente,
                CreatedAt = Now.UtcDateTime,
            });
        await _db.SaveChangesAsync();

        var result = await VacationPlanReconciler.ReconcileAsync(_db, [40], new FixedClock(Now));

        Assert.Equal(0, result.Deleted);
        Assert.Equal(2, await _db.VacationPlans.CountAsync(plan => plan.EmployeeId == 40));
    }
    [Fact]
    public async Task EliminarPlan_hace_borrado_logico_y_libera_las_fechas()
    {
        var start = new DateOnly(2026, 12, 10);
        var end = new DateOnly(2026, 12, 16);

        var created = await _service.PlanificarAsync(1, 10, start, end, unrestricted: false, observaciones: "plan inicial");
        Assert.True(created.Succeeded, created.Error);
        var planId = created.PlanId!.Value;

        var deleted = await _service.EliminarPlanAsync(1, planId, unrestricted: false, motivo: "prueba de borrado lógico");
        Assert.True(deleted.Succeeded, deleted.Error);

        _db.ChangeTracker.Clear();
        var raw = await _db.VacationPlans.IgnoreQueryFilters().SingleAsync(plan => plan.Id == planId);
        Assert.NotNull(raw.DeletedAt);
        Assert.Equal(1, raw.DeletedByEmployeeId);
        Assert.Equal("prueba de borrado lógico", raw.DeleteReason);
        Assert.Equal(0, await _db.VacationPlans.CountAsync(plan => plan.Id == planId));

        // El filtro global libera las fechas: se puede volver a planificar el mismo rango.
        var recreated = await _service.PlanificarAsync(1, 10, start, end, unrestricted: false, observaciones: "recreado");
        Assert.True(recreated.Succeeded, recreated.Error);
        Assert.NotEqual(planId, recreated.PlanId);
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
        decimal ganadas,
        decimal pending,
        decimal accumulated = 0m) => new()
    {
        EmployeeId = employeeId,
        Period = period,
        BagType = bagType,
        EarnedDays = ganadas,
        AccumulatedDays = accumulated,
        PendingBalance = pending,
        PeriodStartDate = new DateOnly(2023, 8, 1),
        PeriodEndDate = new DateOnly(2024, 7, 31),
        MaxUseDate = new DateOnly(2027, 12, 31),
        CalculatedAt = Now.UtcDateTime,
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
