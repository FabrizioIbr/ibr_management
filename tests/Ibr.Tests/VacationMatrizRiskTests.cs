using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Ibr.Tests;

/// <summary>
/// Reglas del semáforo de la Matriz de Riesgo: vencidos y acumulados rompen en el MES ACTUAL (rojo);
/// los días "Altos" (4-6 meses) también entran en la meta unificada y disparan alerta; un plan o
/// solicitud posterior a la fecha de vencimiento del tramo no cubre el riesgo
/// (hay que terminar el goce a más tardar ese día).
/// </summary>
public sealed class VacationMatrizRiskTests(ITestOutputHelper output) : IAsyncLifetime
{
    // Hoy = 19-nov-2026 · ventana Nov 2026 – Feb 2027 · tope crítico = 19-feb-2027 (3 meses).
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 15, 0, 0, TimeSpan.Zero);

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
            Employee(10, "Erick Vencidos"),
            Employee(11, "Rosa Alta"),
            Employee(12, "Luis Plan Tardío"),
            Employee(13, "Ana Cobertura"),
            Employee(14, "Eva Convenio"),
            Employee(15, "Sofi Primer Periodo", hire: new DateOnly(2026, 1, 1)),
            Employee(16, "Convenio con disponible"));

        // Sofi está en su primer periodo: su política confirmada (General) viene de un devengo
        // proporcional en Buk. El nominal (30) no se toma del registro proporcional (26.92).
        _db.PeriodosApiBuk.Add(new VacationApiBuk
        {
            EmployeeId = 15,
            VacationDefinitionId = 8,
            PeriodStartDate = new DateOnly(2026, 1, 1),
            EarnedDays = 26.92m,
            IsProportional = true,
        });

        // 10: 4 días vencidos (prioritaria caducada) → tramo en el mes actual.
        _db.LedgerFinales.Add(Ledger(10, "2023-2024", VacationLedgerCategory.LegalesVencidas,
            pending: 4m, start: new DateOnly(2023, 8, 1), expires: new DateOnly(2026, 6, 30)));

        // 11: 10 días que vencen el 20-feb-2027 (justo PASADO el tope de 3 meses) → "Alto" puro.
        _db.LedgerFinales.Add(Ledger(11, "2026-2027", VacationLedgerCategory.Legales,
            pending: 10m, start: new DateOnly(2026, 8, 1), expires: new DateOnly(2027, 2, 20)));

        // 12: 6 días que vencen el 15-ene-2027 con un plan que termina el 25-ene (DESPUÉS del
        //     vencimiento) → no cubre: enero sigue sin cubrir.
        _db.LedgerFinales.Add(Ledger(12, "2026-2027", VacationLedgerCategory.Legales,
            pending: 6m, start: new DateOnly(2026, 8, 1), expires: new DateOnly(2027, 1, 15)));
        _db.VacationPlans.Add(new VacationPlan
        {
            EmployeeId = 12,
            FechaInicioPropuesta = new DateOnly(2027, 1, 20),
            FechaFinPropuesta = new DateOnly(2027, 1, 25),
            DiasPropuestos = 6m,
            Estado = VacationPlanStatus.Pendiente,
        });

        // 13: los mismos 6 días del 15-ene, cubiertos con una solicitud de Buk que termina el
        //     24-dic (5 d) y un plan local que termina el 6-ene (2 d): ambos ANTES del vencimiento.
        //     Además 8 días normales que vencen en 2028 (bolsa Disponible, fuera del riesgo).
        _db.LedgerFinales.Add(Ledger(13, "2026-2027", VacationLedgerCategory.Legales,
            pending: 6m, start: new DateOnly(2026, 8, 1), expires: new DateOnly(2027, 1, 15)));
        _db.LedgerFinales.Add(Ledger(13, "2027-2028", VacationLedgerCategory.Legales,
            pending: 8m, start: new DateOnly(2027, 8, 1), expires: new DateOnly(2028, 7, 31)));
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 501,
            EmployeeId = 13,
            StartDate = new DateOnly(2026, 12, 20),
            EndDate = new DateOnly(2026, 12, 24),
            CalendarDays = 5m,
            WorkingDays = 5m,
            Status = "submitted",
        });
        _db.VacationPlans.Add(new VacationPlan
        {
            EmployeeId = 13,
            FechaInicioPropuesta = new DateOnly(2027, 1, 5),
            FechaFinPropuesta = new DateOnly(2027, 1, 6),
            DiasPropuestos = 2m,
            Estado = VacationPlanStatus.Pendiente,
        });

        // 14: prioritaria con convenio: 5 pendientes de los que 3 son acumulados → 2 vencidos puros.
        _db.LedgerFinales.Add(Ledger(14, "2023-2024", VacationLedgerCategory.LegalesVencidas,
            pending: 5m, start: new DateOnly(2023, 8, 1), expires: new DateOnly(2027, 5, 1), accumulated: 3m));

        // 16: 1 día AC-VN dentro de una fila vencida y 30 días normales. La tarjeta no debe
        // descontar dos veces el acumulado al calcular el disponible.
        _db.LedgerFinales.AddRange(
            Ledger(16, "2024-2025", VacationLedgerCategory.LegalesVencidas,
                pending: 1m, start: new DateOnly(2024, 2, 1), expires: new DateOnly(2027, 5, 1),
                accumulated: 1m),
            Ledger(16, "2025-2026", VacationLedgerCategory.Legales,
                pending: 30m, start: new DateOnly(2025, 2, 1), expires: new DateOnly(2028, 1, 31)));

        // 15: ingreso 01-ene-2026 → a hoy (19-nov-2026) está en su PRIMER periodo (Ganadas = 0):
        // gozó 5 días en marzo (adelanto) y tiene un plan pendiente de 3 días en diciembre.
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 601,
            EmployeeId = 15,
            StartDate = new DateOnly(2026, 3, 1),
            EndDate = new DateOnly(2026, 3, 5),
            CalendarDays = 5m,
            WorkingDays = 5m,
            Status = "approved",
        });
        _db.VacationPlans.Add(new VacationPlan
        {
            EmployeeId = 15,
            FechaInicioPropuesta = new DateOnly(2026, 12, 1),
            FechaFinPropuesta = new DateOnly(2026, 12, 3),
            DiasPropuestos = 3m,
            Estado = VacationPlanStatus.Pendiente,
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
    public async Task Vencidos_rompen_el_semaforo_en_el_mes_actual()
    {
        var matriz = await _service.GetMatrizAsync(1, unrestricted: false);
        var row = matriz.Rows.Single(item => item.EmployeeId == 10);

        var currentMonth = row.MonthlyRisks[0];
        Assert.Equal(4m, currentMonth.ExpiringDays);
        Assert.Equal(0m, currentMonth.CoveredDays);
        Assert.Equal(4m, currentMonth.RemainingDays);
        Assert.Equal("sin_cubrir", currentMonth.Status);

        Assert.Equal(4m, row.DiasEnRiesgo);
        Assert.Equal(4m, row.PendientesPorPlanificar);
    }

    [Fact]
    public async Task Consulta_operativa_usa_la_matriz_oficial_sin_reconciliar_planes()
    {
        var matriz = await _service.GetMatrizConsultaAsync(1, unrestricted: false);
        var row = matriz.Rows.Single(item => item.EmployeeId == 10);

        Assert.Equal(4m, row.PendingPlanningDays);
        Assert.Equal(4m, row.DiasEnRiesgo);
        Assert.Equal(VacationPlanStatus.Pendiente,
            (await _db.VacationPlans.SingleAsync(plan => plan.EmployeeId == 12)).Estado);
        Assert.Equal(3, await _db.VacationPlans.CountAsync());
    }

    [Fact]
    public async Task Consulta_operativa_limita_el_calculo_a_los_empleados_del_snapshot()
    {
        var matriz = await _service.GetMatrizConsultaAsync(1, unrestricted: false,
            includedEmployeeIds: [10]);

        Assert.Equal(10, Assert.Single(matriz.Rows).EmployeeId);
        Assert.Equal(3, await _db.VacationPlans.CountAsync());
    }

    [Fact]
    public async Task Consulta_operativa_mide_cargas_pequena_y_grande_sin_reconciliar()
    {
        var ids = Enumerable.Range(1000, 100).ToArray();
        _db.Employees.AddRange(ids.Select(id => Employee(id, $"Carga {id}")));
        _db.LedgerFinales.AddRange(ids.Select(id => Ledger(id, "2026-2027", VacationLedgerCategory.Legales,
            pending: 10m, start: new DateOnly(2026, 1, 1), expires: new DateOnly(2027, 12, 31))));
        await _db.SaveChangesAsync();

        var smallTimer = System.Diagnostics.Stopwatch.StartNew();
        var small = await _service.GetMatrizConsultaAsync(1, unrestricted: false, includedEmployeeIds: [ids[0]]);
        smallTimer.Stop();
        var largeTimer = System.Diagnostics.Stopwatch.StartNew();
        var large = await _service.GetMatrizConsultaAsync(1, unrestricted: false, includedEmployeeIds: ids);
        largeTimer.Stop();

        output.WriteLine($"Matriz solo lectura SQLite sintética: 1 empleado={smallTimer.Elapsed.TotalMilliseconds:0.##} ms ({small.Rows.Count} filas); 100 empleados={largeTimer.Elapsed.TotalMilliseconds:0.##} ms ({large.Rows.Count} filas).");
        Assert.Single(small.Rows);
        Assert.Equal(100, large.Rows.Count);
        Assert.Equal(3, await _db.VacationPlans.CountAsync());
    }

    [Fact]
    public async Task Alto_de_4_a_6_meses_entra_en_la_meta_unificada_y_dispara_alerta()
    {
        var matriz = await _service.GetMatrizAsync(1, unrestricted: false);
        var row = matriz.Rows.Single(item => item.EmployeeId == 11);

        // El saldo (10 d) vence el 20-feb-2027: pasado el tope crítico (< 3 meses) pero dentro
        // de la ventana alta (4-6 meses). Ahora entra en la meta unificada y dispara alerta.
        Assert.Equal(10m, row.DaysPending);
        Assert.Equal(10m, row.DaysAlerta);
        Assert.Equal(0m, row.DaysPorVencer);
        Assert.Equal(10m, row.DiasEnRiesgo);
        Assert.Equal(10m, row.PendientesPorPlanificar);
        Assert.Equal(10m, row.MetaPlanificacion);
        Assert.Equal(0m, row.CoberturaMeta);
        Assert.Equal(10m, row.FaltanteMeta);

        var february = row.MonthlyRisks[3];
        Assert.Equal(10m, february.ExpiringDays);
        Assert.Equal(10m, february.DaysAlerta);
        Assert.Equal(0m, february.ExpiringCriticalDays);
        Assert.Equal(10m, february.RemainingAlertaDays);
        Assert.Equal(0m, february.RemainingCriticalDays);
        Assert.All(row.MonthlyRisks.Take(3), risk => Assert.Equal(0m, risk.ExpiringDays));

        // Desglose del popover: la suma de las cinco bolsas cuadra exacta con el saldo total.
        Assert.Equal(10m, row.DiasDisponibles + row.DaysPorVencer + row.DaysAlerta + row.DiasAcumulados + row.DaysVencido);
        Assert.Equal(10m, row.SaldoTotalBuk);
    }

    [Fact]
    public async Task El_acumulado_no_se_resta_dos_veces_en_el_total_de_la_tarjeta()
    {
        var matriz = await _service.GetMatrizAsync(1, unrestricted: false);
        var row = matriz.Rows.Single(item => item.EmployeeId == 16);

        Assert.Equal(0m, row.DaysVencido);
        Assert.Equal(1m, row.DiasAcumulados);
        Assert.Equal(30m, row.DaysPending);
        Assert.Equal(31m, row.SaldoTotalBuk);
        Assert.Equal(
            row.SaldoTotalBuk,
            row.DiasDisponibles + row.DaysPorVencer + row.DaysAlerta + row.DiasAcumulados + row.DaysVencido);
    }

    [Fact]
    public async Task Plan_posterior_a_la_fecha_critica_no_cubre_el_tramo()
    {
        var matriz = await _service.GetMatrizAsync(1, unrestricted: false);
        var row = matriz.Rows.Single(item => item.EmployeeId == 12);
        var january = row.MonthlyRisks[2];

        var detail = Assert.Single(january.RiskDetails);
        Assert.Equal(new DateOnly(2027, 1, 15), detail.ExpirationDate);
        Assert.Equal(6m, january.ExpiringDays);
        Assert.Equal(0m, january.CoveredDays);
        Assert.Equal(6m, january.RemainingDays);
        Assert.Equal("sin_cubrir", january.Status);

        // Coherencia popup ↔ semáforo: el plan tardío (termina el 25-ene, tras el vencimiento)
        // NO cuenta como planificado y los 6 días siguen pendientes por planificar.
        Assert.Equal(0m, row.DaysPlanned);
        Assert.Equal(6m, row.PendientesPorPlanificar);
    }

    [Fact]
    public async Task Plan_local_sin_conciliacion_cubre_antes_del_vencimiento_y_buk_parcial_no_suma()
    {
        var matriz = await _service.GetMatrizAsync(1, unrestricted: false);
        var row = matriz.Rows.Single(item => item.EmployeeId == 13);
        var january = row.MonthlyRisks[2];

        Assert.Equal(6m, january.ExpiringDays);
        // La solicitud de 5 d no está conciliada con ningún plan original: no cubre.
        // El plan local de 2 d (termina el 6-ene) sí cubre 2 d del tramo de enero.
        Assert.Equal(0m, january.BukCoveredDays);
        Assert.Equal(2m, january.CoveredDays);
        Assert.Equal(4m, january.RemainingDays);
        Assert.Equal("sin_cubrir", january.Status);
        Assert.Equal(4m, row.PendientesPorPlanificar);

        // Meta unificada: 6 días en riesgo, cubiertos solo por el plan local de 2 d.
        Assert.Equal(6m, row.MetaPlanificacion);
        Assert.Equal(2m, row.CoberturaMeta);
        Assert.Equal(4m, row.FaltanteMeta);
    }

    [Fact]
    public async Task El_devengo_no_usa_un_30_heredado_cuando_no_hay_evidencia_de_politica()
    {
        var employee = await _db.Employees.SingleAsync(candidate => candidate.EmployeeId == 13);
        employee.DiasVacacionesAnuales = 30m;
        await _db.SaveChangesAsync();

        var matriz = await _service.GetMatrizAsync(1, unrestricted: false);

        var devengo = Assert.Single(matriz.DevengoRows, item => item.EmployeeId == 13);
        Assert.Equal(0m, devengo.AnnualVacationDays);
        Assert.Equal(0m, devengo.MonthlyAccrualDays);
    }

    [Fact]
    public async Task Primer_periodo_sale_de_devengo_y_va_a_la_matriz_de_adelantos()
    {
        var matriz = await _service.GetMatrizAsync(1, unrestricted: false);

        // 15: ingreso 01-ene-2026 con hoy 19-nov-2026 → no cumplió el año (Ganadas = 0):
        // sale de la Matriz de Devengo y entra en la de Adelantos.
        Assert.True(matriz.Rows.Single(item => item.EmployeeId == 15).EsPrimerPeriodo);
        Assert.DoesNotContain(matriz.DevengoRows, item => item.EmployeeId == 15);

        // El resto del equipo (ingreso 2020, más de un periodo) sigue en Riesgo y Devengo.
        Assert.False(matriz.Rows.Single(item => item.EmployeeId == 13).EsPrimerPeriodo);
        Assert.Contains(matriz.DevengoRows, item => item.EmployeeId == 13);
        Assert.DoesNotContain(matriz.AdelantosRows, item => item.EmployeeId == 13);

        var adelanto = Assert.Single(matriz.AdelantosRows, item => item.EmployeeId == 15);
        Assert.Equal(0m, adelanto.Ganadas);
        // 323 días trabajados desde el ingreso × 30/360 d = 26.92 d de truncos a la fecha.
        Assert.Equal(26.92m, adelanto.Truncos);
        // Gozó 5 días en marzo (adelanto) y tiene 3 días planificados en diciembre (proyección).
        Assert.Equal(5m, adelanto.Adelantadas);
        Assert.Equal(3m, adelanto.Proyectadas);
        Assert.Equal(18.92m, adelanto.Disponible);
        Assert.True(adelanto.TieneAdelantos);
        Assert.False(adelanto.SaldoNegativo);
    }

    [Fact]
    public async Task Desglose_fifo_consume_vencidas_acumuladas_por_vencer_y_por_fin_disponibles()
    {
        // 10: solo 4 vencidos → 6 días pedidos gastan la vencida y 2 se quedan sin saldo.
        var vencidos = await _service.GetPlanFifoBreakdownAsync(10, 6m);
        Assert.Equal(4m, vencidos.DiasVencidas);
        Assert.Equal(0m, vencidos.DiasAcumuladas);
        Assert.Equal(0m, vencidos.DiasPorVencer);
        Assert.Equal(0m, vencidos.DiasDisponibles);
        Assert.Equal(2m, vencidos.DiasSinSaldo);

        // 14: 5 pendientes prioritarios con 3 acumulados → 2 vencidos + 3 acumuladas.
        var convenio = await _service.GetPlanFifoBreakdownAsync(14, 4m);
        Assert.Equal(2m, convenio.DiasVencidas);
        Assert.Equal(2m, convenio.DiasAcumuladas);
        Assert.Equal(0m, convenio.DiasPorVencer);
        Assert.Equal(0m, convenio.DiasSinSaldo);

        // 13: 6 por vencer (ene) + 8 disponibles (2028) → un plan de 9 días toca ambas bolsas.
        var mezcla = await _service.GetPlanFifoBreakdownAsync(13, 9m);
        Assert.Equal(0m, mezcla.DiasVencidas);
        Assert.Equal(6m, mezcla.DiasPorVencer);
        Assert.Equal(3m, mezcla.DiasDisponibles);
        Assert.Equal(0m, mezcla.DiasSinSaldo);

        // Pedir más de todo el saldo (14 d) deja 4 días sin cobertura.
        var excedido = await _service.GetPlanFifoBreakdownAsync(13, 18m);
        Assert.Equal(14m, excedido.DiasCubiertos);
        Assert.Equal(4m, excedido.DiasSinSaldo);
    }

    [Fact]
    public async Task Contexto_del_modal_expone_las_cinco_bolsas_con_su_vencimiento()
    {
        var contexto = await _service.GetPlanContextAsync(1, 13, unrestricted: false, horizonMonths: 12);

        Assert.NotNull(contexto);
        Assert.Equal(14m, contexto!.TotalBalance);
        Assert.Equal(6m, contexto.DaysInRisk);
        Assert.Equal(new DateOnly(2027, 1, 15), contexto.CriticalDate);
        Assert.NotNull(contexto.PlanningMatrix);
        Assert.Collection(contexto.PlanningMatrix!.Rows,
            row => Assert.Equal(13, row.EmployeeId));
        Assert.Equal(12, contexto.PlanningMatrix.Months.Count);

        var bolsas = contexto.Buckets.ToDictionary(bucket => bucket.Kind);
        Assert.Equal(6m, bolsas["por_vencer"].AvailableDays);
        Assert.Equal(new DateOnly(2027, 1, 15), bolsas["por_vencer"].Expiration);
        Assert.Equal(8m, bolsas["disponibles"].AvailableDays);
        Assert.Equal(0m, bolsas["vencidas"].AvailableDays);
        Assert.Equal(14m, contexto.Buckets.Sum(bucket => bucket.AvailableDays));
    }

    [Fact]
    public async Task Contexto_separa_vencidas_y_acumuladas_del_convenio()
    {
        var contexto = await _service.GetPlanContextAsync(1, 14, unrestricted: false);

        Assert.NotNull(contexto);
        var bolsas = contexto!.Buckets.ToDictionary(bucket => bucket.Kind);
        Assert.Equal(2m, bolsas["vencidas"].AvailableDays);
        Assert.Equal(3m, bolsas["acumuladas"].AvailableDays);
        Assert.Equal(5m, contexto.DaysInRisk);
        Assert.Equal(5m, contexto.PendingToPlan);
        Assert.Equal(new DateOnly(2027, 5, 1), bolsas["acumuladas"].Expiration);
    }

    [Fact]
    public async Task Proyeccion_fifo_consume_las_bolsas_en_el_orden_del_modal()
    {
        var convenio = await _service.GetPlanContextAsync(1, 14, unrestricted: false);
        var consumo = VacationPlanFifo.Project(convenio!, 4m);
        Assert.Equal(2m, consumo.Single(item => item.Kind == "vencidas").Days);
        Assert.Equal(2m, consumo.Single(item => item.Kind == "acumuladas").Days);
        Assert.DoesNotContain(consumo, item => item.Kind == "sin_saldo");

        var cobertura = await _service.GetPlanContextAsync(1, 13, unrestricted: false);
        var mezcla = VacationPlanFifo.Project(cobertura!, 9m);
        Assert.Equal(6m, mezcla.Single(item => item.Kind == "por_vencer").Days);
        Assert.Equal(3m, mezcla.Single(item => item.Kind == "disponibles").Days);

        var alto = await _service.GetPlanContextAsync(1, 11, unrestricted: false);
        var tramoAlto = VacationPlanFifo.Project(alto!, 10m);
        Assert.Equal(10m, tramoAlto.Single(item => item.Kind == "alto").Days);

        var excedido = VacationPlanFifo.Project(cobertura!, 18m);
        Assert.Equal(4m, excedido.Single(item => item.Kind == "sin_saldo").Days);
    }

    private static Employee Employee(int id, string name, DateOnly? hire = null) => new()
    {
        EmployeeId = id,
        CompanyId = 2,
        FullName = name,
        Email = $"user{id}@example.test",
        Status = "activo",
        BossId = id == 1 ? null : 1,
        HireDate = hire ?? new DateOnly(2020, 1, 1),
    };

    private static VacationLedgerFinal Ledger(
        int employeeId,
        string period,
        string bagType,
        decimal pending,
        DateOnly start,
        DateOnly? expires,
        decimal accumulated = 0m) => new()
        {
            EmployeeId = employeeId,
            Period = period,
            BagType = bagType,
            EarnedDays = 30m,
            AccumulatedDays = accumulated,
            PendingBalance = pending,
            MaxUseDate = expires,
            PeriodStartDate = start,
            PeriodEndDate = start.AddYears(1).AddDays(-1),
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
