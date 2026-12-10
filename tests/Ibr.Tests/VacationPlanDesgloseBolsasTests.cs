using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Planning;
using Ibr.Application.Vacations.Planning.Contratos;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Ibr.Web.Components.Portals.ControlVacaciones;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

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
    private DbContextOptions<IbrDbContext> _options = null!;
    private VacationTeamService _service = null!;
    private FakeAdminService _admin = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        var options = _options;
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

        // Casos reales para comparar DataSource vs servicio.
        _db.Employees.AddRange(Employee(15153, "Marcell Sanchez"), Employee(13664, "Bianco Liza"));
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 15153,
            Period = "2025-2026",
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            PendingBalance = 27m,
            PeriodStartDate = new DateOnly(2025, 4, 29),
            PeriodEndDate = new DateOnly(2026, 4, 28),
            MaxUseDate = new DateOnly(2027, 4, 28),
            CalculatedAt = Now.UtcDateTime,
        });
        _db.VacationPlans.AddRange(
            Plan(15153, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 7), 7m),
            Plan(15153, new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 15), 8m),
            Plan(15153, new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 1), 1m));

        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 13664,
            Period = "2025-2026",
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            TakenDays = 28m,
            PendingBalance = 2m,
            PeriodStartDate = new DateOnly(2025, 1, 19),
            PeriodEndDate = new DateOnly(2026, 1, 18),
            MaxUseDate = new DateOnly(2027, 1, 18),
            CalculatedAt = Now.UtcDateTime,
        });
        _db.VacationPlans.AddRange(
            Plan(13664, new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 30), 8m),
            Plan(13664, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2), 2m));
        _db.VacationRequests.AddRange(
            Request(31875, 13664, new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 30), 8m, "approved"),
            Request(35604, 13664, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2), 2m, "pre_approved"));

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        _admin = new FakeAdminService();
        _service = new VacationTeamService(
            new TestDbContextFactory(options),
            new FakeSettings(),
            _admin,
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
    public async Task Plan_individual_sobre_disponibilidad_queda_persistido_con_bolsa_SinSaldo()
    {
        // El empleado 11 tiene 2 días oficiales; el servicio actualmente acepta un rango de 3.
        var result = await _service.PlanificarAsync(
            1, 11, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3), unrestricted: false);

        Assert.True(result.Succeeded, result.Error);
        var plan = await _db.VacationPlans.AsNoTracking().SingleAsync(item => item.Id == result.PlanId);
        Assert.Contains("\"Tipo\":\"SinSaldo\"", plan.DesgloseBolsas);
    }

    [Fact]
    public async Task Guardado_diferido_devuelve_el_plan_confirmado_para_actualizar_la_vista_sin_recargar()
    {
        var desde = new DateOnly(2026, 12, 1);
        var hasta = new DateOnly(2026, 12, 2);

        var result = await _service.PlanificarAsync(
            1, 11, desde, hasta, unrestricted: false, deferIndicatorSnapshots: true);

        Assert.True(result.Succeeded, result.Error);
        var persisted = Assert.Single(result.Plans!);
        Assert.Equal(result.PlanId, persisted.PlanId);
        Assert.Equal(desde, persisted.StartDate);
        Assert.Equal(hasta, persisted.EndDate);
        Assert.Equal("Pendiente", persisted.Estado);

        // El commit ya ocurrió: la fila existe con el mismo id antes de cualquier recarga derivada.
        var stored = await _db.VacationPlans.AsNoTracking().SingleAsync(item => item.Id == persisted.PlanId);
        Assert.Equal(desde, stored.FechaInicioPropuesta);
        Assert.Equal(hasta, stored.FechaFinPropuesta);
    }

    [Fact]
    public async Task Las_cuatro_operaciones_guardan_sobreasignaciones_como_SinSaldo()
    {
        _service = CreateService(false, false, jointPlanningEnabled: true);
        var individual = await _service.PlanificarAsync(
            1, 11, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2), unrestricted: false);
        Assert.True(individual.Succeeded, individual.Error);
        var individualEdit = await _service.ActualizarPlanAsync(
            1, individual.PlanId!.Value, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3), unrestricted: false);
        Assert.True(individualEdit.Succeeded, individualEdit.Error);

        var pair = await _service.PlanificarConjuntoAsync(
            1, 11,
            new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11),
            new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 15),
            unrestricted: false);
        Assert.True(pair.Succeeded, pair.Error);
        var pairEdit = await _service.ActualizarConjuntoAsync(
            1, pair.PlanId!.Value,
            new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 12),
            new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 15),
            unrestricted: false);
        Assert.True(pairEdit.Succeeded, pairEdit.Error);

        var allocations = await _db.VacationPlans.AsNoTracking()
            .Where(plan => plan.EmployeeId == 11)
            .Select(plan => plan.DesgloseBolsas)
            .ToListAsync();
        Assert.Equal(3, allocations.Count);
        Assert.All(allocations, json => Assert.Contains("\"Tipo\":\"SinSaldo\"", json));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Planificacion_conjunta_desactivada_es_independiente_de_los_controles_mpav(
        bool recommendationsEnabled, bool enforceMinimum)
    {
        _service = CreateService(recommendationsEnabled, enforceMinimum);
        var start1 = new DateOnly(2026, 12, 10);
        var start2 = new DateOnly(2026, 12, 15);

        var created = await _service.PlanificarConjuntoAsync(
            1, 11, start1, start1, start2, start2, unrestricted: false);

        Assert.False(created.Succeeded);
        Assert.Equal("La planificación conjunta está deshabilitada.", created.Error);
        Assert.Empty(await _db.VacationPlans.AsNoTracking().Where(plan => plan.EmployeeId == 11).ToListAsync());

        var connectId = Guid.NewGuid().ToString("N");
        var group = new[] { Plan(11, start1, start1, 1m), Plan(11, start2, start2, 1m) };
        foreach (var plan in group) plan.ConnectId = connectId;
        _db.VacationPlans.AddRange(group);
        await _db.SaveChangesAsync();

        var edited = await _service.ActualizarConjuntoAsync(
            1, group[0].Id, start1, start1.AddDays(1), start2, start2, unrestricted: false);
        Assert.False(edited.Succeeded);
        Assert.Equal(created.Error, edited.Error);
        Assert.Equal(start1, group[0].FechaInicioPropuesta);
        Assert.Equal(start2, group[1].FechaInicioPropuesta);

        var individualEdit = await _service.ActualizarPlanAsync(
            1, group[0].Id, start1, start1, unrestricted: false);
        Assert.False(individualEdit.Succeeded);
        Assert.Equal("Los planes conjuntos no se pueden editar individualmente.", individualEdit.Error);
    }

    [Fact]
    public async Task Planificacion_conjunta_habilitada_funciona_con_mpav_desactivado()
    {
        _service = CreateService(false, false, jointPlanningEnabled: true);
        var start1 = new DateOnly(2026, 12, 10);
        var start2 = new DateOnly(2026, 12, 15);

        var created = await _service.PlanificarConjuntoAsync(
            1, 11, start1, start1, start2, start2, unrestricted: false);

        Assert.True(created.Succeeded, created.Error);
        var plans = await _db.VacationPlans.AsNoTracking()
            .Where(plan => plan.EmployeeId == 11 && plan.ConnectId != null)
            .ToListAsync();
        Assert.Equal(2, plans.Count);

        var edited = await _service.ActualizarConjuntoAsync(
            1, created.PlanId!.Value, start1, start1.AddDays(1), start2, start2, unrestricted: false);
        Assert.True(edited.Succeeded, edited.Error);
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

    [Theory]
    [InlineData(15153)]
    [InlineData(13664)]
    public async Task DataSource_y_servicio_dan_el_mismo_S_bruto_y_existentes(int employeeId)
    {
        var asOf = DateOnly.FromDateTime(Now.DateTime);
        var dataSource = new VacationPlanningDataSource(new TestDbContextFactory(_options), _service);
        var input = await dataSource.GetRitmoInputAsync(1, employeeId, unrestricted: true, asOf, horizonMonths: 12);
        Assert.NotNull(input);

        var inicio = new DateOnly(2027, 2, 1);
        var fin = new DateOnly(2027, 2, 7);
        var resultado = await _service.PlanificarAsync(1, employeeId, inicio, fin, unrestricted: true);
        Assert.True(resultado.Succeeded);
        Assert.NotNull(resultado.Existentes);

        Assert.Equal(input!.SBrutoCents, resultado.SBrutoCents);
        Assert.Equal(input.Existentes, resultado.Existentes);

        var existenteInput = input.Existentes!
            .Sum(item => (item.Fin.DayNumber - item.Inicio.DayNumber + 1) * 100);
        var existenteServicio = resultado.Existentes!
            .Sum(item => (item.Fin.DayNumber - item.Inicio.DayNumber + 1) * 100);
        Assert.Equal(input.SBrutoCents - existenteInput, resultado.SBrutoCents - existenteServicio);

        // La perspectiva de planificación reconoce los planes exactos conciliados una sola vez.
        // Para 13664 el bruto y los existentes son 10 d (2 planes) y la disponibilidad oficial C4
        // sigue siendo 2 d: la base de planificación está separada del saldo oficial.
        var (sBruto, existentes, neto) = employeeId == 15153
            ? (2700, 1600, 1100)
            : (1000, 1000, 0);
        Assert.Equal(sBruto, input.SBrutoCents);
        Assert.Equal(existentes, existenteInput);
        Assert.Equal(neto, input.SBrutoCents - existenteInput);
        if (employeeId == 13664)
        {
            Assert.Equal(200, input.UsableNowCents);
        }
    }

    [Fact]
    public async Task Crear_y_editar_el_mismo_plan_producen_el_mismo_impacto()
    {
        var inicio = new DateOnly(2026, 12, 1);
        var fin = new DateOnly(2026, 12, 7);

        var crear = await _service.PlanificarAsync(1, 10, inicio, fin, unrestricted: false, null, null);
        Assert.True(crear.Succeeded);
        Assert.NotNull(crear.Impacto);

        var editar = await _service.ActualizarPlanAsync(1, crear.PlanId!.Value, inicio, fin, unrestricted: false, null);
        Assert.True(editar.Succeeded);
        Assert.NotNull(editar.Impacto);

        Assert.Equal(crear.Impacto!.SPosterior, editar.Impacto!.SPosterior);
        Assert.Equal(
            crear.Advertencias?.Select(item => item.Codigo) ?? [],
            editar.Advertencias?.Select(item => item.Codigo) ?? []);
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
    public async Task RitmoInput_Marcell_zonas_fijas_con_S_neto_11()
    {
        var dataSource = new VacationPlanningDataSource(
            new TestDbContextFactory(_options), _service, NullLogger<VacationPlanningDataSource>.Instance);
        var asOf = new DateOnly(2026, 11, 20);
        var input = await dataSource.GetRitmoInputAsync(1, 15153, unrestricted: false, asOf, horizonMonths: 12);
        Assert.NotNull(input);

        var existenteCents = input.Existentes.Sum(item =>
            PlanningCents.FromDays(item.Fin.DayNumber - item.Inicio.DayNumber + 1));
        var sNeto = Math.Max(0, input.SBrutoCents - existenteCents);
        Assert.Equal(11, PlanningCents.ToDays(sNeto));

        var entrada = new EntradaRitmo(
            input.FechaReferencia,
            input.FechaLimite,
            PlanningCents.ToDays(input.SBrutoCents),
            PlanningCents.ToDays(input.UsableNowCents),
            Nivel: input.Nivel,
            SeparacionMinimaDias: input.SeparacionMinimaDias,
            MaxDiasEleccion: input.MaxDiasEleccion);
        var simulado = MotorRitmoForma.SimularPlan(new EntradaSimulacion(
            entrada,
            [],
            input.Existentes.Select(item => new BloqueSimulacion(item.Inicio, item.Fin, item.Id)).ToList()));
        Assert.Equal(11m, simulado.SPosterior);
        Assert.Equal("Cubierto", simulado.Meses.Single(item => item.Mes == new DateOnly(2026, 12, 1)).Zona);
        Assert.Equal("Libre", simulado.Meses.Single(item => item.Mes == new DateOnly(2027, 1, 1)).Zona);
        Assert.Equal("UltimoMesLibre", simulado.Meses.Single(item => item.Mes == new DateOnly(2027, 2, 1)).Zona);
        Assert.Equal("Obligatoria", simulado.Meses.Single(item => item.Mes == new DateOnly(2027, 3, 1)).Zona);
    }

    [Fact]
    public async Task Marcell_UI_meses_visibles_etiquetas_y_minimos_desde_el_motor()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 29, 15, 0, 0, TimeSpan.Zero));
        var dataSource = new VacationPlanningDataSource(
            new TestDbContextFactory(_options), _service, NullLogger<VacationPlanningDataSource>.Instance);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PlanificacionControl:MpavRecommendationsEnabled"] = "true",
        }).Build();
        var facade = new MpavVacationPlanningFacade(_service, dataSource, clock);
        var presenter = new PlanningCenterPresenter(
            _service, facade, clock, NullLogger<PlanningCenterPresenter>.Instance, configuration);

        var model = await presenter.LoadAsync(1, 15153, unrestricted: false);
        Assert.NotNull(model);

        var november = model.Months.Single(month => month.Year == 2026 && month.Month == 11);
        Assert.Null(november.Zona);
        Assert.False(november.Habilitado);

        var conEtiqueta = model.Months
            .Where(month => month.Zona is not null)
            .Select(month => (Mes: new DateOnly(month.Year, month.Month, 1), month.Zona))
            .ToList();
        Assert.Equal(
            [
                (new DateOnly(2026, 12, 1), "Cubierto"),
                (new DateOnly(2027, 1, 1), "Libre"),
                (new DateOnly(2027, 2, 1), "UltimoMesLibre"),
                (new DateOnly(2027, 3, 1), "Obligatoria"),
                (new DateOnly(2027, 4, 1), "Obligatoria")
            ],
            conEtiqueta);

        var conZona = model.Months
            .Where(month => month.Zona is not null)
            .OrderBy(month => month.Year)
            .ThenBy(month => month.Month)
            .ToList();
        Assert.All(conZona, month => Assert.Equal(month.MinimoEsteMes, month.Piso));
        for (var index = 0; index + 1 < conZona.Count; index++)
        {
            Assert.Equal(conZona[index].MinimoMesSiguiente, conZona[index + 1].MinimoEsteMes);
        }

        var december = model.Months.Single(month => month.Year == 2026 && month.Month == 12);
        Assert.Equal(6m, december.MinimoEsteMes);
        Assert.Equal(3m, december.MinimoMesSiguiente);
        Assert.All(
            model.Months.Where(month => new DateOnly(month.Year, month.Month, 1) > new DateOnly(2027, 4, 1)),
            month => Assert.Null(month.Zona));
        Assert.NotEmpty(model.Periodos);
        Assert.All(model.Periodos.Where(period => period.Days > 0m), period =>
            Assert.Equal(period.Days, period.PlanCovered + period.BukCovered + period.Faltante));
        Assert.NotEmpty(model.Bags);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Presenter_respeta_independencia_de_recomendaciones_y_obligatoriedad(
        bool recommendationsEnabled, bool enforceMinimum)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 29, 15, 0, 0, TimeSpan.Zero));
        var dataSource = new VacationPlanningDataSource(
            new TestDbContextFactory(_options), _service, NullLogger<VacationPlanningDataSource>.Instance);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PlanificacionControl:MpavRecommendationsEnabled"] = recommendationsEnabled.ToString(),
            ["PlanificacionControl:MpavEnforceMinimum"] = enforceMinimum.ToString(),
        }).Build();
        var presenter = new PlanningCenterPresenter(
            _service, new MpavVacationPlanningFacade(_service, dataSource, clock), clock,
            NullLogger<PlanningCenterPresenter>.Instance, configuration);

        var model = await presenter.LoadAsync(1, 15153, unrestricted: false);

        Assert.NotNull(model);
        bool mpavCalculationsEnabled = recommendationsEnabled || enforceMinimum;
        Assert.Equal(mpavCalculationsEnabled, model.Ritmo is not null);
        Assert.Equal(recommendationsEnabled, model.Scenarios.Count > 0);
        Assert.Equal(mpavCalculationsEnabled, model.Months.Any(month => month.Zona is not null));
        Assert.NotEmpty(model.Periodos);
        Assert.NotEmpty(model.Bags);
        if (!recommendationsEnabled && !enforceMinimum)
        {
            Assert.DoesNotContain(model.Warnings, warning =>
                warning.Code.Contains("MPAV", StringComparison.OrdinalIgnoreCase)
                || warning.Code.Contains("RECOMEND", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task Plan_individual_no_exige_minimo_MPAV_al_crear_ni_editar_en_V1()
    {
        _service = CreateService(enforceMinimum: true);
        _db.Employees.AddRange(Employee(41, "Libre Bajo Piso"), Employee(42, "Obligatoria Bajo Piso"));
        var libreLedger = Ledger(41, "2026-2027", VacationLedgerCategory.Legales, ganadas: 20m, pending: 20m);
        var obligatoriaLedger = Ledger(42, "2026-2027", VacationLedgerCategory.Legales, ganadas: 27m, pending: 27m);
        obligatoriaLedger.MaxUseDate = new DateOnly(2027, 3, 28);
        _db.LedgerFinales.AddRange(libreLedger, obligatoriaLedger);
        await _db.SaveChangesAsync();
        _admin.Vacations[42] = new EmployeeVacationDto(
            42,
            "Obligatoria Bajo Piso",
            "obligatoria@example.test",
            27m,
            0m,
            27m,
            [new VacationPeriodDto(1, new DateOnly(2025, 4, 29), new DateOnly(2026, 4, 28), 27m, 0m, 27m, new DateOnly(2027, 3, 28), false)]);

        var libreStart = new DateOnly(2026, 12, 1);
        var libre = await _service.PlanificarAsync(1, 41, libreStart, libreStart, unrestricted: false);
        Assert.True(libre.Succeeded, libre.Error);
        var libreEdit = await _service.ActualizarPlanAsync(1, libre.PlanId!.Value, libreStart, libreStart, unrestricted: false);
        Assert.True(libreEdit.Succeeded, libreEdit.Error);

        var obligatoriaStart = new DateOnly(2026, 12, 1);
        var obligatoria = await _service.PlanificarAsync(1, 42, obligatoriaStart, obligatoriaStart, unrestricted: false);
        Assert.True(obligatoria.Succeeded, obligatoria.Error);
        var obligatoriaEdit = await _service.ActualizarPlanAsync(
            1, obligatoria.PlanId!.Value, obligatoriaStart, obligatoriaStart, unrestricted: false);
        Assert.True(obligatoriaEdit.Succeeded, obligatoriaEdit.Error);
    }

    [Fact]
    public async Task Piso_desactivado_permite_crear_editar_y_planificar_en_conjunto_bajo_el_piso()
    {
        _service = CreateService(false, false, jointPlanningEnabled: true);
        _db.Employees.Add(Employee(43, "Plan libre"));
        _db.LedgerFinales.Add(Ledger(43, "2026-2027", VacationLedgerCategory.Legales, ganadas: 27m, pending: 27m));
        await _db.SaveChangesAsync();
        _admin.Vacations[43] = new EmployeeVacationDto(
            43, "Plan libre", "libre@example.test", 27m, 0m, 27m,
            [new VacationPeriodDto(1, new DateOnly(2025, 4, 29), new DateOnly(2026, 4, 28), 27m, 0m, 27m, new DateOnly(2027, 3, 28), false)]);

        var first = new DateOnly(2026, 12, 1);
        var second = new DateOnly(2026, 12, 10);
        var created = await _service.PlanificarAsync(1, 43, first, first, unrestricted: false);
        Assert.True(created.Succeeded, created.Error);
        var edited = await _service.ActualizarPlanAsync(1, created.PlanId!.Value, first, first, unrestricted: false);
        Assert.True(edited.Succeeded, edited.Error);
        var deleted = await _service.EliminarPlanAsync(1, created.PlanId.Value, unrestricted: false, motivo: "continuar prueba conjunta");
        Assert.True(deleted.Succeeded, deleted.Error);

        var pair = await _service.PlanificarConjuntoAsync(1, 43, first, first, second, second, unrestricted: false);
        Assert.True(pair.Succeeded, pair.Error);
        var pairEdit = await _service.ActualizarConjuntoAsync(1, pair.PlanId!.Value, first, first, second, second, unrestricted: false);
        Assert.True(pairEdit.Succeeded, pairEdit.Error);
    }

    [Theory]
    [InlineData(VacationFractionationPolicy.FixedFlexible7815)]
    [InlineData(VacationFractionationPolicy.LegacyFlexible)]
    [InlineData(VacationFractionationPolicy.CustomEntitlement)]
    public async Task Plan_conjunto_rechaza_conjunto_invalido_y_no_persiste_tramos(
        VacationFractionationPolicy policy)
    {
        const int employeeId = 44;
        const string period = "2026-2027";
        const string secondPeriod = "2027-2028";
        const string vinculo = "BUK:44:2020-01-01";
        var recognizedDays = policy == VacationFractionationPolicy.CustomEntitlement ? 29.58m : 30m;
        var employee = Employee(employeeId, "Política de fraccionamiento");
        employee.DiasVacacionesAnuales = 30m;
        _db.Employees.Add(employee);
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = employeeId,
            Period = period,
            PeriodStartDate = new DateOnly(2026, 4, 29),
            PeriodEndDate = new DateOnly(2027, 4, 28),
            MaxUseDate = new DateOnly(2028, 4, 28),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = recognizedDays,
            PendingBalance = recognizedDays,
            CalculatedAt = Now.UtcDateTime,
            VinculoLaboralId = vinculo,
            EarningPeriodId = period,
        });
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = employeeId,
            Period = secondPeriod,
            PeriodStartDate = new DateOnly(2027, 4, 29),
            PeriodEndDate = new DateOnly(2028, 4, 28),
            MaxUseDate = new DateOnly(2029, 4, 28),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = recognizedDays,
            PendingBalance = recognizedDays,
            CalculatedAt = Now.UtcDateTime,
            VinculoLaboralId = vinculo,
            EarningPeriodId = secondPeriod,
        });
        _db.VacationFractionationPolicies.Add(new VacationFractionationPolicyRecord
        {
            EmployeeId = employeeId,
            VinculoLaboralId = vinculo,
            EarningPeriodId = period,
            Policy = policy.ToString(),
            PolicyVersion = "test-v1",
            SpecialEntitlement = policy == VacationFractionationPolicy.CustomEntitlement ? recognizedDays : null,
            AdoptedAt = Now.UtcDateTime.AddDays(-10),
            Reason = "Prueba funcional de política adoptada",
            Origin = "Confirmed",
            CreatedAt = Now.UtcDateTime,
        });
        _db.VacationFractionationPolicies.Add(new VacationFractionationPolicyRecord
        {
            EmployeeId = employeeId,
            VinculoLaboralId = vinculo,
            EarningPeriodId = secondPeriod,
            Policy = policy.ToString(),
            PolicyVersion = "test-v1",
            SpecialEntitlement = policy == VacationFractionationPolicy.CustomEntitlement ? recognizedDays : null,
            AdoptedAt = Now.UtcDateTime.AddDays(-10),
            Reason = "Prueba funcional de política adoptada",
            Origin = "Confirmed",
            CreatedAt = Now.UtcDateTime,
        });
        _db.VacationPlans.Add(Plan(employeeId, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 7), 7m));
        await _db.SaveChangesAsync();

        _admin.Vacations[employeeId] = new EmployeeVacationDto(
            employeeId, employee.FullName, employee.Email, recognizedDays * 2m, 0m, recognizedDays * 2m,
            [
                new VacationPeriodDto(1, new DateOnly(2026, 4, 29), new DateOnly(2027, 4, 28), recognizedDays, 0m, recognizedDays, new DateOnly(2028, 4, 28), false),
                new VacationPeriodDto(2, new DateOnly(2027, 4, 29), new DateOnly(2028, 4, 28), recognizedDays, 0m, recognizedDays, new DateOnly(2029, 4, 28), false),
            ]);
        var clock = new FixedClock(Now);
        var fractionation = new VacationFractionationService(new TestDbContextFactory(_options), clock);
        _service = CreateService(recommendationsEnabled: false, enforceMinimum: false,
            jointPlanningEnabled: true, fractionationService: fractionation);

        var single = await fractionation.SimulatePlanAsync(
            employeeId, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 16), DateOnly.FromDateTime(Now.DateTime));
        var futurePeriod = await fractionation.SimulatePlanAsync(
            employeeId, new DateOnly(2027, 5, 3), new DateOnly(2027, 5, 9), DateOnly.FromDateTime(Now.DateTime));
        Assert.NotNull(single);
        Assert.NotNull(futurePeriod);
        Assert.True(single.Diagnostic.IsPolicyPersisted);
        Assert.Equal(policy, single.Diagnostic.Policy);
        Assert.Equal(period, single.Diagnostic.Period);
        Assert.Equal(secondPeriod, futurePeriod.Diagnostic.Period);
        Assert.False(single.HasValidDistribution, single.RejectionReason);
        Assert.False(futurePeriod.HasValidDistribution, futurePeriod.RejectionReason);
        if (policy == VacationFractionationPolicy.CustomEntitlement)
        {
            Assert.Equal(29.58m, single.Diagnostic.Flexible.Capacity);
            Assert.Equal(29.58m, futurePeriod.Diagnostic.Flexible.Capacity);
        }
        var consumedPriorDays = policy == VacationFractionationPolicy.FixedFlexible7815
            ? single.Diagnostic.Fixed7.Planned
            : single.Diagnostic.Flexible.Planned;
        Assert.Equal(7m, consumedPriorDays);

        var individual = await _service.PlanificarAsync(
            1, employeeId, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 10), unrestricted: false);
        Assert.False(individual.Succeeded);

        var firstStart = new DateOnly(2026, 12, 10);
        var firstEnd = new DateOnly(2026, 12, 16);
        var secondStart = new DateOnly(2027, 5, 3);
        var secondEnd = new DateOnly(2027, 5, 9);
        var created = await _service.PlanificarConjuntoAsync(
            1, employeeId, firstStart, firstEnd, secondStart, secondEnd, unrestricted: false);
        Assert.False(created.Succeeded, created.Error);
        Assert.Equal(individual.Error, created.Error);
        Assert.Empty(await _db.VacationPlans.AsNoTracking()
            .Where(plan => plan.EmployeeId == employeeId && plan.ConnectId != null).ToListAsync());

        var connectId = Guid.NewGuid().ToString("N");
        var existingPair = new[]
        {
            Plan(employeeId, firstStart, firstEnd, 7m),
            Plan(employeeId, secondStart, secondEnd, 7m),
        };
        foreach (var row in existingPair) row.ConnectId = connectId;
        _db.VacationPlans.AddRange(existingPair);
        await _db.SaveChangesAsync();
        var update = await _service.ActualizarConjuntoAsync(
            1, existingPair[0].Id, firstStart, firstEnd, secondStart, secondEnd, unrestricted: false);
        Assert.False(update.Succeeded);
        Assert.Equal(individual.Error, update.Error);
        Assert.Equal((firstStart, firstEnd), (existingPair[0].FechaInicioPropuesta, existingPair[0].FechaFinPropuesta));
        Assert.Equal((secondStart, secondEnd), (existingPair[1].FechaInicioPropuesta, existingPair[1].FechaFinPropuesta));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Backend_plan_individual_no_aplica_minimo_mensual_para_cualquier_combinacion_MPAV(
        bool recommendationsEnabled, bool enforceMinimum)
    {
        _db.Employees.Add(Employee(42, "Obligatoria Bajo Piso"));
        var ledger = Ledger(42, "2026-2027", VacationLedgerCategory.Legales, ganadas: 27m, pending: 27m);
        ledger.MaxUseDate = new DateOnly(2027, 3, 28);
        _db.LedgerFinales.Add(ledger);
        await _db.SaveChangesAsync();
        _admin.Vacations[42] = new EmployeeVacationDto(
            42, "Obligatoria Bajo Piso", "obligatoria@example.test", 27m, 0m, 27m,
            [new VacationPeriodDto(1, new DateOnly(2025, 4, 29), new DateOnly(2026, 4, 28), 27m, 0m, 27m, new DateOnly(2027, 3, 28), false)]);
        _service = CreateService(recommendationsEnabled, enforceMinimum);

        var date = new DateOnly(2026, 12, 1);
        var result = await _service.PlanificarAsync(1, 42, date, date, unrestricted: false);

        Assert.True(result.Succeeded, result.Error);
    }

    [Fact]
    public async Task Planificador_rechaza_fechas_pasadas_y_solapamientos()
    {
        var past = new DateOnly(2026, 11, 19);
        var pastResult = await _service.PlanificarAsync(1, 10, past, past, unrestricted: false);
        Assert.False(pastResult.Succeeded);
        Assert.Contains("anterior a hoy", pastResult.Error, StringComparison.OrdinalIgnoreCase);

        var occupiedStart = new DateOnly(2026, 12, 1);
        var occupiedEnd = new DateOnly(2026, 12, 7);
        var overlap = await _service.PlanificarAsync(1, 15153, occupiedStart, occupiedEnd, unrestricted: false);
        Assert.False(overlap.Succeeded);
        Assert.Contains("plan", overlap.Error, StringComparison.OrdinalIgnoreCase);

        var outsideTeam = await _service.PlanificarAsync(1, 99999, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 10), unrestricted: false);
        Assert.False(outsideTeam.Succeeded);
        Assert.Contains("equipo", outsideTeam.Error, StringComparison.OrdinalIgnoreCase);
    }

    private VacationTeamService CreateService(bool enforceMinimum) => CreateService(false, enforceMinimum);

    private VacationTeamService CreateService(
        bool recommendationsEnabled,
        bool enforceMinimum,
        bool jointPlanningEnabled = false,
        VacationFractionationService? fractionationService = null) => new(
        new TestDbContextFactory(_options),
        new FakeSettings(),
        _admin,
        new FixedClock(Now),
        new MemoryCache(new MemoryCacheOptions()),
        new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
        NullLogger<VacationTeamService>.Instance,
        controlOptions: Options.Create(new PlanificacionControlOptions
        {
            MpavRecommendationsEnabled = recommendationsEnabled,
            MpavEnforceMinimum = enforceMinimum,
            JointPlanningEnabled = jointPlanningEnabled,
        }),
        fractionationService: fractionationService);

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

    private static VacationPlan Plan(int employeeId, DateOnly inicio, DateOnly fin, decimal dias) => new()
    {
        EmployeeId = employeeId,
        FechaInicioPropuesta = inicio,
        FechaFinPropuesta = fin,
        DiasPropuestos = dias,
        Estado = "Pendiente",
        CreatedAt = Now.UtcDateTime,
        UpdatedAt = Now.UtcDateTime,
    };

    private static VacationRequest Request(
        int vacationId,
        int employeeId,
        DateOnly inicio,
        DateOnly fin,
        decimal dias,
        string status) => new()
    {
        VacationId = vacationId,
        EmployeeId = employeeId,
        StartDate = inicio,
        EndDate = fin,
        CalendarDays = dias,
        WorkingDays = dias,
        Status = status,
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

        public Dictionary<int, EmployeeVacationDto> Vacations { get; } = new();

        public Task<EmployeeVacationDto?> GetEmployeeVacationsAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Vacations.GetValueOrDefault(employeeId));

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
