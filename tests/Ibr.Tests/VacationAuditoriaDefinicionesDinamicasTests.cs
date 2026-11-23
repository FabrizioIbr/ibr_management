using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Reglas definitivas de la auditoría (Opción A): la bolsa de cada fila de Vacaciones_ApiBuk la
/// decide el catálogo dinámico de definiciones —sin whitelist de DefinitionID (8, 12, 16)— y las
/// Tomadas de C4 solo descuentan solicitudes estrictamente <c>approved</c> (pre_approved y
/// submitted quedan como "Ejecutado" en la matriz, sin tocar el saldo).
/// </summary>
public sealed class VacationAuditoriaDefinicionesDinamicasTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 15, 0, 0, TimeSpan.Zero);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private VacationLedgerConsolidatorService _consolidator = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 1, Name = "IBR", IsActive = true });
        _db.Employees.AddRange(
            Employee(10, "Gloría Tiempo Parcial"),
            Employee(11, "Vera Vencidas por Nombre"));

        _db.VacationDefinitions.AddRange(
            Definition(8, "general", "General", "legales", "Legales"),
            Definition(12, "tiempo_parcial_ibr_peru_s_a", "Tiempo parcial (IBR PERU S.A.)", "legales", "Legales"),
            Definition(16, "politica_legales_vencidas", "Política Legales vencidas", "legales_vencidas", "Legales vencidas"),
            Definition(20, "arrastre_2020", "Arrastre de vacaciones vencidas 2020", "otro_tipo", "Otro Tipo"));

        // Gloria: su historial (C4) dice 35.98 ganadas (Def-8 30 + Def-12 5.98) y 5 tomadas approved.
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2026-2027",
            PeriodStartDate = new DateOnly(2026, 1, 1),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 35.98m,
            TakenDays = 5m,
            PendingBalance = 30.98m,
            CalculatedAt = Now.UtcDateTime
        });

        // Vera: 6 días arrastrados por una definición que SOLO se reconoce como vencida por su nombre.
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 11,
            Period = "2026-2027",
            PeriodStartDate = new DateOnly(2026, 1, 1),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            ExpiredDays = 6m,
            TakenDays = 0m,
            PendingBalance = 24m,
            CalculatedAt = Now.UtcDateTime
        });

        _db.PeriodosApiBuk.AddRange(
            Api(10, 8, 30m),
            Api(10, 12, 5.98m),
            Api(10, 12, 2.5m, proportional: true), // trunca: no entra en la auditoría de Legales
            Api(11, 8, 30m),
            Api(11, 20, 6m));

        _db.VacationRequests.AddRange(
            new VacationRequest
            {
                VacationId = 101,
                EmployeeId = 10,
                StartDate = new DateOnly(2026, 2, 2),
                EndDate = new DateOnly(2026, 2, 13),
                CalendarDays = 12m,
                WorkingDays = 5m,
                Status = "approved",
                RequestedAt = Now.UtcDateTime
            },
            // Preaprobada: NO debe contar como Tomadas (antes descuadraba F3 por 4 días).
            new VacationRequest
            {
                VacationId = 102,
                EmployeeId = 10,
                StartDate = new DateOnly(2026, 12, 1),
                EndDate = new DateOnly(2026, 12, 6),
                CalendarDays = 6m,
                WorkingDays = 4m,
                Status = "pre_approved",
                RequestedAt = Now.UtcDateTime
            });

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _consolidator = new VacationLedgerConsolidatorService(new TestDbContextFactory(options), new AllowAllWriteGuard(), new FixedClock(Now));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Gloria_def12_cuadra_sin_whitelist_y_preaprobada_no_descuadra_solicitudes()
    {
        var result = await _consolidator.AuditarEmpleadoContraC4Async(10);

        Assert.Equal(0, result.TotalFilas);
        Assert.Empty(await _db.Conciliaciones.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Definicion_reconocida_como_vencida_por_nombre_no_baja_en_legales()
    {
        var result = await _consolidator.AuditarEmpleadoContraC4Async(11);

        // Sin catálogo dinámico la Def-20 habría caído en Legales (F1 30 vs 36) y Vencidas (F2 6 vs 0).
        Assert.Equal(0, result.TotalFilas);
        Assert.Empty(await _db.Conciliaciones.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Solicitud_aprobada_de_mas_si_descuadra_solicitudes()
    {
        // Control: la regla approved-only sigue detectando el descuadre real.
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 103,
            EmployeeId = 10,
            StartDate = new DateOnly(2026, 3, 2),
            EndDate = new DateOnly(2026, 3, 6),
            CalendarDays = 5m,
            WorkingDays = 3m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime
        });
        await _db.SaveChangesAsync();

        var result = await _consolidator.AuditarEmpleadoContraC4Async(10);

        Assert.Equal(1, result.TotalFilas);
        var fila = await _db.Conciliaciones.AsNoTracking().SingleAsync();
        Assert.Equal("Solicitudes", fila.Concept);
        Assert.Equal(5m, fila.DaysC1);
        Assert.Equal(8m, fila.DaysC3);
    }

    [Fact]
    public async Task Reingreso_ignora_devengos_de_api_anteriores_al_ingreso()
    {
        // Caso Henry Gomez (Doc. 73110984): Buk arrastra 5 días Def-8 del periodo 2020, pero él
        // ingresó el 20-ene-2021. Esos días no deben descuadrar F1.
        _db.Employees.Add(new Employee
        {
            EmployeeId = 12,
            CompanyId = 1,
            FullName = "Henry Reingreso",
            Email = "henry@example.test",
            Status = "activo",
            HireDate = new DateOnly(2021, 1, 20),
        });
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 12,
            Period = "2021-2022",
            PeriodStartDate = new DateOnly(2021, 1, 20),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            TakenDays = 0m,
            PendingBalance = 30m,
            CalculatedAt = Now.UtcDateTime
        });
        _db.PeriodosApiBuk.AddRange(
            Api(12, 8, 1m, start: new DateOnly(2020, 1, 20)), // pre-ingreso
            Api(12, 8, 4m, start: new DateOnly(2020, 1, 20)), // pre-ingreso
            Api(12, 8, 30m, start: new DateOnly(2021, 1, 20)));
        await _db.SaveChangesAsync();

        var result = await _consolidator.AuditarEmpleadoContraC4Async(12);

        Assert.Equal(0, result.TotalFilas);
    }

    [Fact]
    public async Task Reingreso_ignora_tambien_las_filas_de_c4_anteriores_al_ingreso()
    {
        // Espejo del caso: si el C4 (espejo del Excel) tuviera una anualidad previa al ingreso,
        // tampoco se espera contra Buk (nada cuenta antes del HireDate).
        _db.Employees.Add(new Employee
        {
            EmployeeId = 13,
            CompanyId = 1,
            FullName = "Rosa PreIngreso",
            Email = "rosa@example.test",
            Status = "activo",
            HireDate = new DateOnly(2021, 6, 1),
        });
        _db.LedgerFinales.AddRange(
            new VacationLedgerFinal
            {
                EmployeeId = 13, Period = "2020-2021", PeriodStartDate = new DateOnly(2020, 6, 1),
                BagType = VacationLedgerCategory.Legales, EarnedDays = 30m, CalculatedAt = Now.UtcDateTime
            },
            new VacationLedgerFinal
            {
                EmployeeId = 13, Period = "2021-2022", PeriodStartDate = new DateOnly(2021, 6, 1),
                BagType = VacationLedgerCategory.Legales, EarnedDays = 30m, CalculatedAt = Now.UtcDateTime
            });
        _db.PeriodosApiBuk.Add(Api(13, 8, 30m, start: new DateOnly(2021, 6, 1)));
        await _db.SaveChangesAsync();

        var result = await _consolidator.AuditarEmpleadoContraC4Async(13);

        Assert.Equal(0, result.TotalFilas);
    }

    [Fact]
    public async Task Primer_periodo_que_continua_el_ingreso_si_cuenta()
    {
        // Buk ancla el aniversario a la fecha de tenencia (aquí, 1 día antes del ingreso).
        // Ese periodo continúa el ingreso: NO es pre-ingreso y debe seguir cuadrando F1.
        _db.Employees.Add(new Employee
        {
            EmployeeId = 14,
            CompanyId = 1,
            FullName = "Sidney Tenencia",
            Email = "sidney@example.test",
            Status = "activo",
            HireDate = new DateOnly(2013, 9, 2),
        });
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 14,
            Period = "2013-2014",
            PeriodStartDate = new DateOnly(2013, 9, 2),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            CalculatedAt = Now.UtcDateTime
        });
        _db.PeriodosApiBuk.Add(Api(14, 8, 30m, start: new DateOnly(2013, 9, 1)));
        await _db.SaveChangesAsync();

        var result = await _consolidator.AuditarEmpleadoContraC4Async(14);

        Assert.Equal(0, result.TotalFilas);
    }

    private static Employee Employee(int id, string name) => new()
    {
        EmployeeId = id,
        CompanyId = 1,
        FullName = name,
        Email = $"user{id}@example.test",
        Status = "activo",
        HireDate = new DateOnly(2020, 1, 1),
    };

    private static VacationDefinition Definition(
        int id, string code, string name, string typeCode, string typeName) => new()
    {
        DefinitionId = id,
        Code = code,
        Name = name,
        VacationTypeCode = typeCode,
        VacationTypeName = typeName,
        LastSyncAt = Now.UtcDateTime,
    };

    private static VacationApiBuk Api(
        int employeeId, int definitionId, decimal days, bool proportional = false, DateOnly? start = null) => new()
    {
        EmployeeId = employeeId,
        VacationDefinitionId = definitionId,
        PeriodStartDate = start ?? new DateOnly(2026, 1, 1),
        PeriodEndDate = (start ?? new DateOnly(2026, 1, 1)).AddYears(1).AddDays(-1),
        EarnedDays = days,
        IsProportional = proportional,
        Compensated = false,
        SyncedAt = Now.UtcDateTime,
    };

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
