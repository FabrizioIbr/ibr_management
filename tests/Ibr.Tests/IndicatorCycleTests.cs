using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations.Indicators;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Calendario y disparo manual del ciclo gerencial: la apertura oficial puede generarse
/// inmediatamente desde la ejecución manual; el día 5 cierra y abre automáticamente, sin
/// duplicar la apertura existente.
/// </summary>
public sealed class IndicatorCycleTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();

        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true });
        db.Employees.Add(new Employee
        {
            EmployeeId = 50000,
            CompanyId = 2,
            FullName = "Colaborador Ciclo",
            Email = "ciclo@example.test",
            Status = "activo",
            HireDate = new DateOnly(2024, 1, 1)
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 50000,
            Period = "2026-2027",
            BagType = VacationLedgerCategory.Legales,
            MaxUseDate = new DateOnly(2027, 2, 28),
            PendingBalance = 10m,
            CalculatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public void Calendario_cubre_febrero_y_cambio_de_anio()
    {
        var enero = new DateOnly(2027, 1, 1);
        Assert.Equal(new DateOnly(2027, 1, 5), IndicatorCycleCalendar.FechaApertura(enero));
        Assert.Equal(new DateOnly(2027, 4, 5), IndicatorCycleCalendar.FechaCierre(enero));
        Assert.Equal(new DateOnly(2027, 3, 31), IndicatorCycleCalendar.FinHorizonte(enero));

        var febrero = new DateOnly(2027, 2, 1);
        Assert.Equal(new DateOnly(2027, 2, 5), IndicatorCycleCalendar.FechaApertura(febrero));
        Assert.Equal(new DateOnly(2027, 5, 5), IndicatorCycleCalendar.FechaCierre(febrero));
        Assert.Equal(new DateOnly(2027, 4, 30), IndicatorCycleCalendar.FinHorizonte(febrero));

        var diciembre = new DateOnly(2027, 12, 1);
        Assert.Equal(new DateOnly(2028, 3, 5), IndicatorCycleCalendar.FechaCierre(diciembre));
        Assert.Equal(new DateOnly(2028, 2, 29), IndicatorCycleCalendar.FinHorizonte(diciembre));
    }

    [Fact]
    public async Task Manual_diciembre_genera_la_apertura_diciembre_febrero_con_fecha_efectiva()
    {
        var effectiveDate = new DateOnly(2026, 12, 10);
        await Service(effectiveDate).CaptureOpeningPendingAsync(manual: true);

        await using var db = new IbrDbContext(_options);
        var apertura = await db.IndicatorCaptureManifests.SingleAsync(x => x.CicloHito == "apertura");
        Assert.Equal((short)2026, apertura.Anio);
        Assert.Equal((byte)12, apertura.Mes);
        Assert.Equal(effectiveDate, apertura.FechaReferencia);
        Assert.Equal(new DateOnly(2026, 12, 5), apertura.FechaProgramada);
        Assert.Equal("Tardia", apertura.Estado);
        Assert.True(apertura.Finalizada);

        var snapshot = await db.IndicatorSnapshots.SingleAsync(x =>
            x.CicloHito == "apertura" && x.Anio == 2026 && x.Mes == 12);
        Assert.Equal(10m, snapshot.DiasNecesarios);
        Assert.True(await db.IndicatorSnapshotNeedDetails.AnyAsync(x => x.SnapshotId == snapshot.SnapshotId));
    }

    [Fact]
    public async Task Manual_05_01_no_duplica_ni_sobrescribe_la_apertura()
    {
        await Service(new DateOnly(2026, 12, 10)).CaptureOpeningPendingAsync(manual: true);

        var january = Service(new DateOnly(2027, 1, 5));
        await january.CapturePendingAsync();
        await january.CaptureOpeningPendingAsync();

        await using var db = new IbrDbContext(_options);
        Assert.Equal(2, await db.IndicatorCaptureManifests.CountAsync(x => x.CicloHito == "apertura"));
        var apertura = await db.IndicatorCaptureManifests.SingleAsync(x => x.CicloHito == "apertura" && x.Anio == 2026);
        Assert.Equal(new DateOnly(2026, 12, 10), apertura.FechaReferencia);
        Assert.Equal(10m, await db.IndicatorSnapshots
            .Where(x => x.CicloHito == "apertura" && x.Anio == 2026 && x.Mes == 12)
            .SumAsync(x => x.DiasNecesarios));
        Assert.Empty(await db.IndicatorCaptureManifests.Where(x => x.CicloHito == "cierre").ToListAsync());
    }

    [Fact]
    public async Task Automatico_05_01_abre_enero_y_no_cierra()
    {
        var january = Service(new DateOnly(2027, 1, 5));
        await january.CapturePendingAsync();
        await january.CaptureOpeningPendingAsync();

        await using var db = new IbrDbContext(_options);
        var apertura = await db.IndicatorCaptureManifests.SingleAsync(x => x.CicloHito == "apertura");
        Assert.Equal((short)2027, apertura.Anio);
        Assert.Equal((byte)1, apertura.Mes);
        Assert.True(apertura.Finalizada);
        Assert.Empty(await db.IndicatorCaptureManifests.Where(x => x.CicloHito == "cierre").ToListAsync());
    }

    [Fact]
    public async Task Reintento_manual_es_idempotente()
    {
        var service = Service(new DateOnly(2026, 12, 10));
        await service.CaptureOpeningPendingAsync(manual: true);
        await service.CaptureOpeningPendingAsync(manual: true);

        await using var db = new IbrDbContext(_options);
        Assert.Single(await db.IndicatorCaptureManifests.Where(x => x.CicloHito == "apertura").ToListAsync());
        Assert.Equal(1, await db.IndicatorSnapshots.CountAsync(x =>
            x.CicloHito == "apertura" && x.Anio == 2026 && x.Mes == 12));
    }

    [Fact]
    public async Task Ciclos_superpuestos_seguimiento_mensual_y_cierre_al_final_del_horizonte()
    {
        await Service(new DateOnly(2026, 12, 10)).CaptureOpeningPendingAsync(manual: true);

        decimal aperturaNeed;
        await using (var db = new IbrDbContext(_options))
        {
            aperturaNeed = await db.IndicatorSnapshots
                .Where(x => x.CicloHito == "apertura" && x.Anio == 2026 && x.Mes == 12)
                .SumAsync(x => x.DiasNecesarios);

            var ledger = await db.LedgerFinales.SingleAsync();
            ledger.PendingBalance = 100m;
            await db.SaveChangesAsync();
        }

        await RunScheduled(Service(new DateOnly(2027, 1, 5)));
        await RunScheduled(Service(new DateOnly(2027, 2, 5)));
        await RunScheduled(Service(new DateOnly(2027, 3, 5)));

        await using (var db = new IbrDbContext(_options))
        {
            var manifest = await db.IndicatorCaptureManifests
                .SingleAsync(x => x.CicloHito == "cierre" && x.Anio == 2026 && x.Mes == 12);
            Assert.True(manifest.Finalizada);

            var cierre = await db.IndicatorSnapshots
                .SingleAsync(x => x.CicloHito == "cierre" && x.Anio == 2026 && x.Mes == 12);
            Assert.Equal(aperturaNeed, cierre.DiasNecesarios);
            Assert.NotEqual(100m, cierre.DiasNecesarios);

            var aperturaFebrero = await db.IndicatorCaptureManifests
                .SingleAsync(x => x.CicloHito == "apertura" && x.Anio == 2027 && x.Mes == 3);
            Assert.True(aperturaFebrero.Finalizada);
            Assert.Equal(new DateOnly(2027, 1, 5), await db.IndicatorCaptureManifests
                .Where(x => x.CicloHito == "seguimiento" && x.Anio == 2026 && x.Mes == 12)
                .Select(x => x.FechaFotografia).FirstAsync());
            Assert.True(await db.IndicatorCaptureManifests.AnyAsync(x =>
                x.CicloHito == "seguimiento" && x.Anio == 2027 && x.Mes == 1
                && x.FechaFotografia == new DateOnly(2027, 2, 5)));
        }
    }

    [Fact]
    public async Task Manual_posterior_solo_actualiza_avance_sin_cerrar_ni_cambiar_la_necesidad()
    {
        await Service(new DateOnly(2026, 12, 10)).CaptureOpeningPendingAsync(manual: true);

        await using (var db = new IbrDbContext(_options))
        {
            var ledger = await db.LedgerFinales.SingleAsync();
            ledger.PendingBalance = 100m;
            await db.SaveChangesAsync();
        }

        var laterManual = Service(new DateOnly(2027, 2, 5));
        await laterManual.CapturePendingAsync(manual: true);

        await using (var db = new IbrDbContext(_options))
        {
            Assert.Empty(await db.IndicatorCaptureManifests.Where(x => x.CicloHito == "cierre").ToListAsync());
            Assert.Equal(10m, await db.IndicatorSnapshots
                .Where(x => x.CicloHito == "apertura" && x.Anio == 2026 && x.Mes == 12)
                .SumAsync(x => x.DiasNecesarios));
            Assert.True(await db.IndicatorSnapshots.AnyAsync(x =>
                x.CicloHito == "avance" && x.Anio == 2026 && x.Mes == 12 && x.VersionCalculo == 2));
        }
    }

    [Fact]
    public async Task Fecha_no_oficial_no_crea_fotografias_historicas()
    {
        await Service(new DateOnly(2026, 12, 10)).CaptureOpeningPendingAsync(manual: true);

        var offDate = Service(new DateOnly(2027, 1, 20));
        await offDate.CapturePendingAsync();

        await using var db = new IbrDbContext(_options);
        var photo = await db.IndicatorCaptureManifests.SingleAsync(x => x.CicloHito == "seguimiento");
        Assert.Equal(new DateOnly(2027, 1, 20), photo.FechaFotografia);
        Assert.Equal(new DateOnly(2027, 1, 5), photo.FechaProgramada);
        Assert.Equal(new DateOnly(2027, 1, 20), photo.FechaReferencia);
        Assert.DoesNotContain(await db.IndicatorCaptureManifests.ToListAsync(), x => x.CicloHito == "cierre");
        Assert.False(await db.IndicatorSnapshots.AnyAsync(x => x.CicloHito == "avance" && x.Anio == 2026 && x.Mes == 12));

        await Service(new DateOnly(2027, 1, 21)).CapturePendingAsync();
        await using var afterRetry = new IbrDbContext(_options);
        Assert.Single(await afterRetry.IndicatorCaptureManifests.Where(x => x.CicloHito == "seguimiento").ToListAsync());
    }

    [Fact]
    public async Task Automatico_antes_del_05_01_no_crea_fotografias_oficiales()
    {
        var service = Service(new DateOnly(2026, 12, 3));
        await service.CapturePendingAsync();

        await using var db = new IbrDbContext(_options);
        Assert.Empty(await db.IndicatorCaptureManifests.Where(x => x.CicloHito == "apertura" || x.CicloHito == "cierre").ToListAsync());
        Assert.True(await db.IndicatorSnapshots.AnyAsync(x => x.CicloHito == "operativo" && x.VersionCalculo == 1));
    }

    [Fact]
    public async Task Avance_diario_no_reemplaza_los_snapshots_operativos_v1()
    {
        await Service(new DateOnly(2026, 12, 10)).CaptureOpeningPendingAsync(manual: true);

        var january = Service(new DateOnly(2027, 1, 20));
        await january.CapturePendingAsync(manual: true);

        await using var db = new IbrDbContext(_options);
        Assert.True(await db.IndicatorSnapshots.AnyAsync(x => x.CicloHito == "avance" && x.Anio == 2026 && x.Mes == 12 && x.VersionCalculo == 2));
        Assert.True(await db.IndicatorSnapshots.AnyAsync(x => x.CicloHito == "operativo" && x.VersionCalculo == 1));
        Assert.Empty(await db.IndicatorSnapshots.Where(x =>
            x.CicloHito == "operativo" && x.VersionCalculo == 2).ToListAsync());
    }

    [Fact]
    public async Task Captura_excluye_como_excepciones_a_colaboradores_que_el_lector_no_puede_evaluar()
    {
        await using (var db = new IbrDbContext(_options))
        {
            db.Employees.AddRange(
                Employee(50001, "Alta reciente", new DateOnly(2026, 12, 1)),
                Employee(50002, "Saldo cero", new DateOnly(2020, 1, 1)),
                Employee(50003, "Revisión histórica", new DateOnly(2020, 1, 1)));
            await db.SaveChangesAsync();
        }

        // El lector conserva bloqueos estrictos; Indicadores registra esos colaboradores como excepciones.
        var rows = new[]
        {
            Ledger(50000, 0m, new DateOnly(2027, 3, 31)),
            Ledger(50002, 0m, new DateOnly(2027, 3, 31), confidence: "Baja"),
            Ledger(50003, 0m, new DateOnly(2026, 3, 31))
        };
        var reader = new FakePlanningLedgerReader(rows, new HashSet<int> { 50001, 50002, 50003 });
        await Service(new DateOnly(2026, 12, 10), reader).CaptureOpeningPendingAsync(manual: true);

        await using var verify = new IbrDbContext(_options);
        var manifest = await verify.IndicatorCaptureManifests.SingleAsync(x => x.CicloHito == "apertura");
        Assert.True(manifest.Finalizada);
        Assert.Equal(4, manifest.UniversoEsperado);
        Assert.Equal(1, manifest.FilasCapturadas);
        Assert.Equal(1, await verify.IndicatorSnapshots.CountAsync(x => x.CicloHito == "apertura" && x.VersionCalculo == 2));
        Assert.Equal(new[] { 50001, 50002, 50003 }, await verify.IndicatorCaptureExceptions
            .OrderBy(x => x.EmployeeId).Select(x => x.EmployeeId).ToArrayAsync());
    }

    [Fact]
    public async Task Apertura_excluye_y_traza_ingresos_posteriores_sin_reducir_la_cobertura_evaluable()
    {
        await using (var db = new IbrDbContext(_options))
        {
            db.Employees.Add(Employee(50004, "Ingreso futuro", new DateOnly(2026, 12, 11)));
            await db.SaveChangesAsync();
        }

        var reader = new FakePlanningLedgerReader([], new HashSet<int>());
        var result = Assert.Single(await Service(new DateOnly(2026, 12, 10), reader)
            .CaptureOpeningPendingAsync(manual: true));

        Assert.False(result.EsProvisional);
        await using var verify = new IbrDbContext(_options);
        var manifest = await verify.IndicatorCaptureManifests.SingleAsync(x => x.CicloHito == "apertura");
        Assert.True(manifest.Finalizada);
        Assert.Equal(1, manifest.UniversoEsperado);
        Assert.Equal(1, manifest.UniversoEvaluado);
        Assert.Equal(1, manifest.FilasCapturadas);
        var exclusion = await verify.IndicatorCaptureExceptions.SingleAsync();
        Assert.Equal(50004, exclusion.EmployeeId);
        Assert.Equal("IngresoFuturo", exclusion.TipoExcepcion);
        Assert.Equal("Excluida", exclusion.Estado);
        Assert.False(exclusion.DiasIndeterminados);
    }

    [Fact]
    public async Task Colaborador_con_ingreso_vigente_y_solo_truncas_se_evalua_con_necesidad_critica_cero()
    {
        var truncaLedger = Ledger(50000, 1.25m, new DateOnly(2027, 3, 31));
        truncaLedger.TruncatedDays = 1.25m;
        truncaLedger.Confidence = "Media";
        var reader = new FakePlanningLedgerReader([truncaLedger], new HashSet<int>());

        await Service(new DateOnly(2026, 12, 10), reader).CaptureOpeningPendingAsync(manual: true);

        await using var verify = new IbrDbContext(_options);
        var snapshot = await verify.IndicatorSnapshots.SingleAsync(x => x.CicloHito == "apertura");
        var manifest = await verify.IndicatorCaptureManifests.SingleAsync(x => x.CicloHito == "apertura");
        Assert.Equal(0m, snapshot.DiasNecesarios);
        Assert.Equal(1, manifest.UniversoEsperado);
        Assert.Equal(1, manifest.UniversoEvaluado);
        Assert.Equal(1, manifest.FilasCapturadas);
    }

    [Fact]
    public async Task Bloqueo_que_afecta_obligacion_critica_impide_captura_y_explica_el_motivo()
    {
        await using (var db = new IbrDbContext(_options))
        {
            var ledger = await db.LedgerFinales.SingleAsync();
            ledger.PendingBalance = 10m;
            await db.SaveChangesAsync();
        }

        var reader = new FakePlanningLedgerReader([Ledger(50000, 10m, new DateOnly(2027, 2, 28))], new HashSet<int> { 50000 });
        var result = await Service(new DateOnly(2026, 12, 10), reader).CaptureOpeningPendingAsync(manual: true);

        Assert.Contains(result, capture => capture.EsProvisional && capture.UniversoIndeterminado == 1);
        await using var verify = new IbrDbContext(_options);
        var manifest = await verify.IndicatorCaptureManifests.SingleAsync(x => x.CicloHito == "apertura");
        Assert.True(manifest.Finalizada);
        Assert.Equal("ConExcepciones", manifest.Estado);
        Assert.Equal(1, manifest.UniversoEsperado);
        Assert.Equal(0, manifest.FilasCapturadas);
        Assert.Equal(1, manifest.UniversoIndeterminado);
        Assert.Empty(await verify.IndicatorSnapshots.Where(x => x.CicloHito == "apertura" && x.VersionCalculo == 2).ToListAsync());
        var exception = await verify.IndicatorCaptureExceptions.SingleAsync();
        Assert.Equal(50000, exception.EmployeeId);
        Assert.Null(exception.DiasConocidos);
        Assert.True(exception.DiasIndeterminados);

        Assert.Equal(0, await Service(new DateOnly(2026, 12, 10), reader)
            .ResolveEmployeeExceptionsAsync(50000, "QA"));
        var resolved = await Service(new DateOnly(2026, 12, 10))
            .ResolveEmployeeExceptionsAsync(50000, "QA");
        Assert.Equal(1, resolved);
        await using var after = new IbrDbContext(_options);
        Assert.Equal("Resuelta", (await after.IndicatorCaptureExceptions.SingleAsync()).Estado);
    }

    [Fact]
    public async Task Evidencia_ausente_en_colaborador_antiguo_se_reporta_como_necesidad_indeterminable()
    {
        await using (var db = new IbrDbContext(_options))
        {
            var employee = await db.Employees.SingleAsync(x => x.EmployeeId == 50000);
            employee.HireDate = new DateOnly(2020, 1, 1);
            await db.LedgerFinales.ExecuteDeleteAsync();
            await db.SaveChangesAsync();
        }

        var reader = new FakePlanningLedgerReader([], new HashSet<int> { 50000 });
        var result = await Service(new DateOnly(2026, 12, 10), reader).CaptureOpeningPendingAsync(manual: true);

        Assert.Contains(result, capture => capture.EsProvisional && capture.UniversoIndeterminado == 1);
        await using var verify = new IbrDbContext(_options);
        var manifest = await verify.IndicatorCaptureManifests.SingleAsync(x => x.CicloHito == "apertura");
        Assert.True(manifest.Finalizada);
        Assert.Equal("ConExcepciones", manifest.Estado);
        Assert.Equal(1, manifest.UniversoIndeterminado);
        var exception = await verify.IndicatorCaptureExceptions.SingleAsync();
        Assert.Equal(50000, exception.EmployeeId);
        Assert.Null(exception.DiasConocidos);
        Assert.True(exception.DiasIndeterminados);
    }

    [Fact]
    public async Task Resolucion_manual_crea_nueva_version_sin_reescribir_la_fotografia_anterior()
    {
        var reader = new FakePlanningLedgerReader(
            [Ledger(50000, 10m, new DateOnly(2027, 2, 28))], new HashSet<int> { 50000 });
        var date = new DateOnly(2026, 12, 10);
        await Service(date, reader).CaptureAsync(2026, 12, SnapshotMode.Apertura,
            captureDate: date, allowOffSchedule: true, captureVersion: 1);

        Assert.Equal(1, await Service(date).ResolveEmployeeExceptionsAsync(50000, "QA"));
        var second = await Service(date).CaptureAsync(2026, 12, SnapshotMode.Apertura,
            captureDate: date, allowOffSchedule: true, captureVersion: 2);
        Assert.False(second.EsProvisional);

        await using var db = new IbrDbContext(_options);
        var manifests = await db.IndicatorCaptureManifests
            .Where(x => x.CicloHito == "apertura").OrderBy(x => x.CapturaVersion).ToListAsync();
        Assert.Equal(2, manifests.Count);
        Assert.Equal(0, manifests[0].UniversoEvaluado);
        Assert.Equal(1, manifests[0].UniversoIndeterminado);
        Assert.Equal("ConExcepciones", manifests[0].Estado);
        Assert.Equal(1, manifests[1].UniversoEvaluado);
        Assert.Equal(0, manifests[1].UniversoIndeterminado);
        Assert.Empty(await db.IndicatorSnapshots.Where(x => x.CicloHito == "apertura"
            && x.CapturaVersion == 1).ToListAsync());
        Assert.Single(await db.IndicatorSnapshots.Where(x => x.CicloHito == "apertura"
            && x.CapturaVersion == 2).ToListAsync());
        Assert.Equal("Resuelta", (await db.IndicatorCaptureExceptions.SingleAsync()).Estado);
    }

    [Fact]
    public async Task Version_de_captura_conserva_fotografia_y_reutiliza_need_key()
    {
        var service = Service(new DateOnly(2026, 12, 10));
        await service.CaptureAsync(2026, 12, SnapshotMode.Apertura,
            captureDate: new DateOnly(2026, 12, 10), allowOffSchedule: true, captureVersion: 1);
        await service.CaptureAsync(2026, 12, SnapshotMode.Apertura,
            captureDate: new DateOnly(2026, 12, 10), allowOffSchedule: true, captureVersion: 2);

        await using var db = new IbrDbContext(_options);
        Assert.Equal(2, await db.IndicatorCaptureManifests.CountAsync(x => x.CicloHito == "apertura"));
        Assert.Equal(2, await db.IndicatorSnapshots.CountAsync(x => x.CicloHito == "apertura"));
        Assert.Equal(new short[] { 1, 2 }, await db.IndicatorCaptureManifests
            .OrderBy(x => x.CapturaVersion).Select(x => x.CapturaVersion).ToArrayAsync());
        var keys = await db.IndicatorSnapshotNeedDetails.AsNoTracking()
            .Select(x => x.NeedKey).Distinct().ToListAsync();
        Assert.Single(keys);
        Assert.False(string.IsNullOrWhiteSpace(keys[0]));
    }

    private IndicatorSnapshotService Service(DateOnly today, IPlanningLedgerReader? reader = null) =>
        new(new TestDbContextFactory(_options), new FixedClock(new DateTimeOffset(today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero)), new FakeSettings(), planningLedgerReader: reader);

    private static async Task RunScheduled(IndicatorSnapshotService service)
    {
        await service.CapturePendingAsync();
        await service.CaptureOpeningPendingAsync();
    }

    private static Employee Employee(int id, string name, DateOnly hireDate) => new()
    {
        EmployeeId = id, CompanyId = 2, FullName = name, Email = $"{id}@example.test", Status = "activo", HireDate = hireDate
    };

    private static VacationLedgerFinal Ledger(int employeeId, decimal balance, DateOnly? maxUse, string? confidence = null) => new()
    {
        EmployeeId = employeeId, Period = "2026-2027", BagType = VacationLedgerCategory.Legales,
        MaxUseDate = maxUse, PendingBalance = balance, Confidence = confidence,
        CalculatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
    };

    private sealed class FakePlanningLedgerReader(
        IReadOnlyList<VacationLedgerFinal> rows,
        IReadOnlySet<int> blockedEmployees) : IPlanningLedgerReader
    {
        public Task<PlanningLedgerSnapshot> LoadAsync(IbrDbContext db, IReadOnlyCollection<int> employeeIds, DateOnly asOf,
            CancellationToken cancellationToken = default) => Task.FromResult(new PlanningLedgerSnapshot(
                rows.Where(row => employeeIds.Contains(row.EmployeeId)).ToList(), new Dictionary<int, decimal>())
            { BlockedEmployees = blockedEmployees });
    }

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 60);

        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
