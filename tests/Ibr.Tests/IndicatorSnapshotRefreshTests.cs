using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations.Indicators;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using Xunit.Abstractions;
using Xunit;

namespace Ibr.Tests;

/// <summary>
/// El refresco operativo de snapshots (guardar/cancelar plan, sync BUK) no debe reescribir un mes
/// cerrado; solo un recÃ¡lculo histÃ³rico explÃ­cito puede hacerlo.
/// </summary>
public sealed class IndicatorSnapshotRefreshTests(ITestOutputHelper output) : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private readonly CountingCommandInterceptor _interceptor = new();

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(_interceptor)
            .Options;
        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();

        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR PerÃº", IsActive = true });
        db.Employees.Add(new Employee
        {
            EmployeeId = 50000,
            CompanyId = 2,
            FullName = "Colaborador Snapshot",
            Email = "snapshot@example.test",
            Status = "activo",
            HireDate = new DateOnly(2024, 1, 1)
        });
        db.IndicatorSnapshots.Add(new IndicatorSnapshot
        {
            Anio = 2026,
            Mes = 10,
            EmployeeId = 50000,
            DiasNecesarios = 99m,
            Cerrado = true,
            ActualizadoEn = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Lectura_de_ciclo_limita_historial_y_vencimientos_futuros_al_arbol_autorizado()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.AddRange(
                new Employee
                {
                    EmployeeId = 50001, CompanyId = 2, FullName = "Equipo directo",
                    Email = "directo@example.test", Status = "activo", BossId = 50000
                },
                new Employee
                {
                    EmployeeId = 50002, CompanyId = 2, FullName = "Fuera del alcance",
                    Email = "fuera@example.test", Status = "activo"
                },
                new Employee
                {
                    EmployeeId = 50003, CompanyId = 2, FullName = "Vence en enero",
                    Email = "enero@example.test", Status = "activo", BossId = 50000
                });
            seed.IndicatorSnapshots.AddRange(
                new IndicatorSnapshot
                {
                    Anio = 2026, Mes = 12, CicloHito = "apertura", VersionCalculo = 2,
                    EmployeeId = 50000, DiasNecesarios = 1m
                },
                new IndicatorSnapshot
                {
                    Anio = 2026, Mes = 12, CicloHito = "apertura", VersionCalculo = 2,
                    EmployeeId = 50001, DiasNecesarios = 5m
                },
                new IndicatorSnapshot
                {
                    Anio = 2026, Mes = 12, CicloHito = "apertura", VersionCalculo = 2,
                    EmployeeId = 50002, DiasNecesarios = 1_507.91m
                },
                new IndicatorSnapshot
                {
                    Anio = 2027, Mes = 1, CicloHito = "operativo", VersionCalculo = 1,
                    EmployeeId = 50003, DiasNecesarios = 2m
                },
                new IndicatorSnapshot
                {
                    Anio = 2027, Mes = 1, CicloHito = "operativo", VersionCalculo = 1,
                    EmployeeId = 50002, DiasNecesarios = 99m
                });
            seed.IndicatorCaptureManifests.Add(new IndicatorCaptureManifest
            {
                Anio = 2026, Mes = 12, CicloHito = "apertura", VersionCalculo = 2,
                InicioHorizonte = new DateOnly(2026, 12, 1), FinHorizonte = new DateOnly(2027, 2, 28),
                FechaProgramada = new DateOnly(2026, 12, 5), FechaReferencia = new DateOnly(2026, 12, 5),
                FechaCapturaUtc = new DateTime(2026, 12, 5, 5, 0, 0, DateTimeKind.Utc),
                Estado = "Capturada", UniversoEsperado = 3, FilasCapturadas = 3,
                UniversoEvaluado = 3, Finalizada = true
            });
            await seed.SaveChangesAsync();
        }

        var service = new IndicatorSnapshotService(
            new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero)),
            new FakeSettings());

        var result = await service.GetAsync(new IndicatorQuery(2026, 12, "ciclo"), 50000, unrestricted: false);

        Assert.Equal("Dic 2026–Feb 2027", IndicatorCycleCalendar.Etiqueta(new DateOnly(2026, 12, 1)));
        Assert.Equal(new DateOnly(2027, 1, 5), result.CycleMilestones.Single(item => item.Code == "seguimiento").FechaProgramada);
        Assert.Equal(6m, Assert.Single(result.CycleHistory).Necesidad);
        var future = Assert.Single(result.FutureRisk);
        Assert.Equal(50003, future.EmployeeId);
        Assert.Equal(2m, future.Dias);
    }

    [Fact]
    public async Task Lectura_de_resumen_usa_solo_el_snapshot_y_sus_detalles_de_necesidad()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            var ledger = new VacationLedgerFinal
            {
                EmployeeId = 50000, Period = "2025-2026", BagType = VacationLedgerCategory.Legales,
                PendingBalance = 5m, MaxUseDate = new DateOnly(2027, 1, 31), IsCurrent = true,
                CalculatedAt = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc)
            };
            seed.LedgerFinales.Add(ledger);
            seed.IndicatorSnapshots.Add(new IndicatorSnapshot
            {
                Anio = 2026, Mes = 12, CicloHito = "apertura", VersionCalculo = 2,
                EmployeeId = 50000, DiasNecesarios = 5m, DiasPlanificados = 3m,
                DiasRegistrados = 2m, DiasEjecutados = 1m,
                ActualizadoEn = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc)
            });
            seed.IndicatorCaptureManifests.Add(new IndicatorCaptureManifest
            {
                Anio = 2026, Mes = 12, CicloHito = "apertura", VersionCalculo = 2,
                InicioHorizonte = new DateOnly(2026, 12, 1), FinHorizonte = new DateOnly(2027, 2, 28),
                FechaProgramada = new DateOnly(2026, 12, 5), FechaReferencia = new DateOnly(2026, 12, 5),
                Estado = "Capturada", UniversoEsperado = 1, FilasCapturadas = 1,
                UniversoEvaluado = 1, Finalizada = true
            });
            await seed.SaveChangesAsync();
            var snapshot = await seed.IndicatorSnapshots.SingleAsync(row => row.EmployeeId == 50000 && row.Mes == 12);
            seed.IndicatorSnapshotNeedDetails.Add(new IndicatorSnapshotNeedDetail
            {
                SnapshotId = snapshot.SnapshotId, EmployeeId = snapshot.EmployeeId, LedgerId = ledger.Id,
                Periodo = "2025-2026", EarningPeriodId = "2025-2026", Bolsa = VacationLedgerCategory.Legales,
                FechaVencimiento = new DateOnly(2027, 1, 31), Clasificacion = "por-vencer", DiasNecesarios = 5m,
                InicioHorizonte = new DateOnly(2026, 12, 1), FinHorizonte = new DateOnly(2027, 2, 28),
                NeedKey = IndicatorNeedProjector.BuildKey(50000, null, "2025-2026", "2025-2026",
                    VacationLedgerCategory.Legales, new DateOnly(2027, 1, 31))
            });
            await seed.SaveChangesAsync();
        }

        var service = new IndicatorSnapshotService(new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero)), new FakeSettings());
        _interceptor.Reset();
        var summaryTimer = System.Diagnostics.Stopwatch.StartNew();
        var result = await service.GetAsync(new IndicatorQuery(2026, 12, "ciclo"), 0,
            unrestricted: true, summaryOnly: true);
        summaryTimer.Stop();
        output.WriteLine($"Resumen snapshot SQLite sintético: {summaryTimer.Elapsed.TotalMilliseconds:0.##} ms; consultas SQL={_interceptor.TotalCount}; filas={result.Rows.Count}.");

        Assert.Single(result.Rows);
        Assert.Equal(5m, result.Totales.Necesario);
        var dueMonth = Assert.Single(result.FutureRisk);
        Assert.Equal(2027, dueMonth.Anio);
        Assert.Equal(1, dueMonth.Mes);
        Assert.Equal(5m, dueMonth.Dias);
        Assert.Empty(result.CycleHistory);
        Assert.Empty(result.CycleMilestones);
        Assert.Equal(0, _interceptor.CountContaining("Vacaciones_LedgerFinal"));
        Assert.Equal(0, _interceptor.CountContaining("Solicitudes_Vacaciones"));
        Assert.Equal(0, _interceptor.CountContaining("Planificacion_Vacaciones"));
    }

    [Fact]
    public async Task Recalculo_diciembre_reconstruye_apertura_y_excluye_truncos()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.LedgerFinales.AddRange(
                new VacationLedgerFinal
                {
                    EmployeeId = 50000,
                    Period = "2024-2025",
                    BagType = VacationLedgerCategory.LegalesVencidas,
                    MaxUseDate = new DateOnly(2026, 11, 30),
                    PendingBalance = 3m,
                    CalculatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new VacationLedgerFinal
                {
                    EmployeeId = 50000,
                    Period = "2025-2026",
                    BagType = VacationLedgerCategory.Legales,
                    MaxUseDate = new DateOnly(2027, 1, 31),
                    PendingBalance = 27m,
                    TruncatedDays = 5m,
                    CalculatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
                });
            seed.VacationRequests.Add(new VacationRequest
            {
                VacationId = 7000,
                EmployeeId = 50000,
                StartDate = new DateOnly(2026, 12, 1),
                EndDate = new DateOnly(2026, 12, 8),
                CalendarDays = 8m,
                WorkingDays = 8m,
                Status = "approved",
                RequiereAuditoria = false
            });
            seed.VacationPlans.Add(new VacationPlan
            {
                EmployeeId = 50000,
                FechaInicioPropuesta = new DateOnly(2026, 12, 1),
                FechaFinPropuesta = new DateOnly(2026, 12, 8),
                DiasPropuestos = 8m,
                Estado = VacationPlanStatus.Confirmado,
                Origen = VacationPlanOrigin.BukIncorporado,
                SolicitudId = 7000
            });
            await seed.SaveChangesAsync();
        }

        var service = new IndicatorSnapshotService(
            new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero)),
            new FakeSettings());

        var updated = await service.RecalcularEmpleadoAsync(
            employeeId: 50000, anio: 2026, mes: 12, overwriteClosed: true);

        Assert.True(updated);
        await using var db = new IbrDbContext(_options);
        var snapshot = await db.IndicatorSnapshots.AsNoTracking()
            .SingleAsync(item => item.EmployeeId == 50000 && item.Anio == 2026 && item.Mes == 12);
        // El embudo reconoce 8 días por las fechas aprobadas, pero sin asignaciones contables
        // efectivas no se reincorporan a la apertura operativa.
        Assert.Equal(25m, snapshot.DiasNecesarios);
        Assert.Equal(25m, snapshot.DiasSaldoRiesgo);
        Assert.Equal(8m, snapshot.DiasPlanificados);
        Assert.Equal(8m, snapshot.DiasRegistrados);
        Assert.Equal(8m, snapshot.DiasEjecutados);
        Assert.Equal(8m, snapshot.DiasPlanificadosTotal);
        Assert.Equal(33m, snapshot.DiasNecesariosDevengo);
        Assert.Equal(25m, snapshot.DiasSaldoDevengo);
        Assert.Equal(5m, snapshot.DiasTruncosExcluidos);
        Assert.Equal("C", snapshot.PoliticaVencidos);

        // Un dÃ­a despuÃ©s, sin movimientos nuevos, la apertura debe seguir igual: el goce ya
        // aplicado estÃ¡ incorporado y no se descuenta dos veces.
        var later = new IndicatorSnapshotService(
            new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)),
            new FakeSettings());
        Assert.True(await later.RecalcularEmpleadoAsync(50000, 2026, 12));
        await using var laterDb = new IbrDbContext(_options);
        var laterSnapshot = await laterDb.IndicatorSnapshots.AsNoTracking()
            .SingleAsync(item => item.EmployeeId == 50000 && item.Anio == 2026 && item.Mes == 12);
        Assert.Equal(25m, laterSnapshot.DiasNecesarios);
        Assert.Equal(33m, laterSnapshot.DiasNecesariosDevengo);
        Assert.Equal(25m, laterSnapshot.DiasSaldoRiesgo);
        Assert.Equal(25m, laterSnapshot.DiasSaldoDevengo);
    }

    [Fact]
    public async Task Solicitud_aprobada_que_empieza_hoy_sin_movimiento_no_se_reincorpora()
    {
        const string period = "2024-2025";
        const string link = "BUK:50000:2024-01-01";
        await SeedAccountAsync(30m, 21m, new DateOnly(2026, 12, 31), period, link);
        await AddRequestAsync(37584, new DateOnly(2026, 12, 17), new DateOnly(2026, 12, 17), 1m);

        var snapshot = await RecalculateAsync(2026, 12, new DateOnly(2026, 12, 17));

        Assert.Equal(1m, snapshot.DiasEjecutados);
        Assert.Equal(21m, snapshot.DiasNecesarios);
    }

    [Fact]
    public async Task Erick_reincorpora_consumo_contable_y_no_la_reserva_aprobada()
    {
        await using var db = new IbrDbContext(_options);
        const string period = "2024-2025";
        const string link = "BUK:50000:2024-01-01";
        await SeedAccountAsync(30m, 21m, new DateOnly(2026, 12, 31), period, link);
        var accrued = NewMovement(VacationMovementType.Devengo, 30m, new DateOnly(2024, 1, 1), period, link, 100);
        var november = NewMovement(VacationMovementType.Goce, -8m, new DateOnly(2026, 11, 20), period, link, 101, 34349);
        var december = NewMovement(VacationMovementType.Goce, -1m, new DateOnly(2026, 12, 2), period, link, 102, 34350);
        db.VacationMovements.AddRange(accrued, november, december);
        await db.SaveChangesAsync();
        db.VacationRequestAssignments.AddRange(
            Assignment(34349, november.Id, 8m, period, link),
            Assignment(34350, december.Id, 1m, period, link));
        await AddRequestAsync(34349, new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 27), 8m);
        await AddRequestAsync(34350, new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 2), 1m);
        await AddRequestAsync(37584, new DateOnly(2026, 12, 17), new DateOnly(2026, 12, 17), 1m);
        await db.SaveChangesAsync();

        var snapshot = await RecalculateAsync(2026, 12, new DateOnly(2026, 12, 17));

        Assert.Equal(2m, snapshot.DiasEjecutados); // El embudo también reconoce la reserva que empieza hoy.
        Assert.Equal(22m, snapshot.DiasNecesarios); // 21 de saldo + solo 1 ya contabilizado.
    }

    [Fact]
    public async Task Apertura_v2_congela_necesidad_original_y_separa_goce_de_reserva()
    {
        const string period = "2025-2026";
        const string link = "BUK:50000:2025-01-01";
        await SeedAccountAsync(30m, 21m, new DateOnly(2026, 12, 31), period, link);
        int consumedMovementId;
        int novemberMovementId;
        await using (var db = new IbrDbContext(_options))
        {
            db.VacationMovements.Add(NewMovement(VacationMovementType.Devengo, 30m, new DateOnly(2025, 1, 1), period, link, 499));
            var november = NewMovement(VacationMovementType.Goce, -8m, new DateOnly(2026, 11, 20), period, link, 498, 34349);
            var consumed = NewMovement(VacationMovementType.Goce, -1m, new DateOnly(2026, 12, 2), period, link, 500, 34350);
            db.VacationMovements.AddRange(november, consumed);
            await db.SaveChangesAsync();
            novemberMovementId = november.Id;
            consumedMovementId = consumed.Id;
        }
        Assert.True(consumedMovementId > 0);
        await AddRequestAsync(34349, new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 27), 8m);
        await AddRequestAsync(34350, new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 2), 1m);
        await AddRequestAsync(37584, new DateOnly(2026, 12, 17), new DateOnly(2026, 12, 17), 1m);
        await using (var db = new IbrDbContext(_options))
        {
            db.VacationRequestAssignments.Add(Assignment(34349, novemberMovementId, 8m, period, link));
            db.VacationRequestAssignments.Add(Assignment(34350, consumedMovementId, 1m, period, link));
            await db.SaveChangesAsync();
        }

        var service = new IndicatorSnapshotService(new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero)), new FakeSettings());
        var result = await service.CaptureAsync(2026, 12, SnapshotMode.Apertura,
            captureDate: new DateOnly(2026, 12, 17), allowOffSchedule: true);

        Assert.Equal(1, result.Empleados);
        await using var verify = new IbrDbContext(_options);
        var snapshot = await verify.IndicatorSnapshots.AsNoTracking()
            .SingleAsync(row => row.EmployeeId == 50000 && row.Anio == 2026 && row.Mes == 12
                && row.CicloHito == "apertura" && row.VersionCalculo == 2);
        Assert.Equal(22m, snapshot.DiasNecesarios);
        Assert.Equal(1m, snapshot.DiasEjecutados);
        Assert.Equal(2m, snapshot.DiasRegistrados);
    }

    [Fact]
    public async Task Versionado_de_apertura_preserva_la_captura_y_rechaza_reintento_con_version_previa()
    {
        const string period = "2025-2026";
        const string link = "BUK:50000:2025-01-01";
        await SeedAccountAsync(30m, 21m, new DateOnly(2026, 12, 31), period, link);
        int novemberMovementId;
        int consumedMovementId;
        await using (var db = new IbrDbContext(_options))
        {
            db.VacationMovements.Add(NewMovement(VacationMovementType.Devengo, 30m, new DateOnly(2025, 1, 1), period, link, 599));
            var novemberConsumed = NewMovement(VacationMovementType.Goce, -8m, new DateOnly(2026, 11, 20), period, link, 598, 39000);
            var consumed = NewMovement(VacationMovementType.Goce, -1m, new DateOnly(2026, 12, 2), period, link, 600, 39001);
            db.VacationMovements.AddRange(novemberConsumed, consumed);
            await db.SaveChangesAsync();
            novemberMovementId = novemberConsumed.Id;
            consumedMovementId = consumed.Id;
        }
        await AddRequestAsync(39000, new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 27), 8m);
        await AddRequestAsync(39001, new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 2), 1m);
        await AddRequestAsync(39002, new DateOnly(2026, 12, 17), new DateOnly(2026, 12, 17), 1m);
        await using (var db = new IbrDbContext(_options))
        {
            db.VacationRequestAssignments.Add(Assignment(39000, novemberMovementId, 8m, period, link));
            db.VacationRequestAssignments.Add(Assignment(39001, consumedMovementId, 1m, period, link));
            await db.SaveChangesAsync();
        }

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        var snapshotService = new IndicatorSnapshotService(new TestDbContextFactory(_options), clock, new FakeSettings());
        await snapshotService.CaptureAsync(2026, 12, SnapshotMode.Apertura,
            captureDate: new DateOnly(2026, 12, 17), allowOffSchedule: true, captureVersion: 5);
        var versioning = new IndicatorOpeningVersionService(new TestDbContextFactory(_options), snapshotService,
            clock, new AllowWritesGuard());

        var attempts = await Task.WhenAll(
            TryVersionAsync(versioning),
            TryVersionAsync(versioning));

        Assert.Single(attempts, result => result is not null);
        Assert.Single(attempts, result => result is null);
        await using var verify = new IbrDbContext(_options);
        var versions = await verify.IndicatorSnapshots.AsNoTracking()
            .Where(row => row.Anio == 2026 && row.Mes == 12 && row.EmployeeId == 50000
                && row.CicloHito == "apertura" && row.VersionCalculo == 2)
            .OrderBy(row => row.CapturaVersion)
            .ToListAsync();
        Assert.Equal(new short[] { 5, 6 }, versions.Select(row => row.CapturaVersion));
        Assert.All(versions, row => Assert.Equal(22m, row.DiasNecesarios));
        Assert.All(versions, row => Assert.Equal(1m, row.DiasEjecutados));

        await using (var seedInvalid = new IbrDbContext(_options))
        {
            seedInvalid.IndicatorSnapshots.Add(new IndicatorSnapshot
            {
                Anio = 2026, Mes = 12, CicloHito = "apertura", VersionCalculo = 2,
                CapturaVersion = 7, EmployeeId = 50000, DiasNecesarios = 999m
            });
            seedInvalid.IndicatorCaptureManifests.Add(new IndicatorCaptureManifest
            {
                Anio = 2026, Mes = 12, CicloHito = "apertura", VersionCalculo = 2,
                CapturaVersion = 7, InicioHorizonte = new DateOnly(2026, 12, 1),
                FinHorizonte = new DateOnly(2027, 2, 28), FechaProgramada = new DateOnly(2026, 12, 5),
                FechaReferencia = new DateOnly(2026, 12, 17), Estado = "Incompleta",
                UniversoEsperado = 1, FilasCapturadas = 0, Finalizada = false
            });
            await seedInvalid.SaveChangesAsync();
        }

        var officialView = await snapshotService.GetAsync(new IndicatorQuery(2026, 12, "ciclo"),
            0, unrestricted: true, summaryOnly: true);
        Assert.Equal(22m, officialView.Totales.Necesario);
        Assert.Equal(2m, officialView.Totales.Registrado);
        Assert.Equal(1m, officialView.Totales.Ejecutado);
        var controlView = await snapshotService.GetAsync(new IndicatorQuery(2026, 12, "ciclo"),
            0, unrestricted: true);
        Assert.Equal(22m, controlView.Totales.Necesario);
        Assert.Equal(2m, controlView.Totales.Registrado);
        Assert.Equal(1m, controlView.Totales.Ejecutado);

        async Task<IndicatorOpeningVersionResult?> TryVersionAsync(IIndicatorOpeningVersionService service)
        {
            try
            {
                return await service.CaptureNextOpeningVersionAsync(2026, 12, 5, allowOffSchedule: true);
            }
            catch (IndicatorOpeningVersionConflictException)
            {
                return null;
            }
        }
    }

    private sealed class AllowWritesGuard : IImpersonationWriteGuard
    {
        public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task Consumo_parcial_reincorpora_solo_los_dias_efectivos_asignados()
    {
        await using var db = new IbrDbContext(_options);
        const string period = "2024-2025";
        const string link = "BUK:50000:2024-01-01";
        await SeedAccountAsync(30m, 28m, new DateOnly(2026, 12, 31), period, link);
        var accrued = NewMovement(VacationMovementType.Devengo, 30m, new DateOnly(2024, 1, 1), period, link, 200);
        var consumed = NewMovement(VacationMovementType.Goce, -2m, new DateOnly(2026, 12, 15), period, link, 201, 37601);
        db.VacationMovements.AddRange(accrued, consumed);
        await db.SaveChangesAsync();
        db.VacationRequestAssignments.Add(Assignment(37601, consumed.Id, 2m, period, link));
        await AddRequestAsync(37601, new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 17), 3m);
        await db.SaveChangesAsync();

        var snapshot = await RecalculateAsync(2026, 12, new DateOnly(2026, 12, 17));

        Assert.Equal(3m, snapshot.DiasEjecutados);
        Assert.Equal(30m, snapshot.DiasNecesarios);
    }

    [Fact]
    public async Task Goce_completamente_revertido_no_se_reincorpora()
    {
        await using var db = new IbrDbContext(_options);
        const string period = "2024-2025";
        const string link = "BUK:50000:2024-01-01";
        await SeedAccountAsync(30m, 30m, new DateOnly(2026, 12, 31), period, link);
        var accrued = NewMovement(VacationMovementType.Devengo, 30m, new DateOnly(2024, 1, 1), period, link, 300);
        var consumed = NewMovement(VacationMovementType.Goce, -2m, new DateOnly(2026, 12, 15), period, link, 301, 37602);
        db.VacationMovements.AddRange(accrued, consumed);
        await db.SaveChangesAsync();
        var reversal = NewMovement(VacationMovementType.Goce, 2m, new DateOnly(2026, 12, 16), period, link, 302);
        reversal.ReversalOfMovementId = consumed.Id;
        db.VacationMovements.Add(reversal);
        db.VacationRequestAssignments.Add(Assignment(37602, consumed.Id, 2m, period, link));
        await AddRequestAsync(37602, new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 16), 2m);
        await db.SaveChangesAsync();

        var snapshot = await RecalculateAsync(2026, 12, new DateOnly(2026, 12, 17));

        Assert.Equal(2m, snapshot.DiasEjecutados);
        Assert.Equal(30m, snapshot.DiasNecesarios);
    }

    [Fact]
    public async Task Consumo_total_se_reincorpora_aunque_el_saldo_actual_sea_cero()
    {
        await using var db = new IbrDbContext(_options);
        const string period = "2024-2025";
        const string link = "BUK:50000:2024-01-01";
        await SeedAccountAsync(1m, 0m, new DateOnly(2026, 12, 31), period, link);
        var accrued = NewMovement(VacationMovementType.Devengo, 1m, new DateOnly(2024, 1, 1), period, link, 400);
        var consumed = NewMovement(VacationMovementType.Goce, -1m, new DateOnly(2026, 12, 16), period, link, 401, 37603);
        db.VacationMovements.AddRange(accrued, consumed);
        await db.SaveChangesAsync();
        db.VacationRequestAssignments.Add(Assignment(37603, consumed.Id, 1m, period, link));
        await AddRequestAsync(37603, new DateOnly(2026, 12, 16), new DateOnly(2026, 12, 16), 1m);
        await db.SaveChangesAsync();

        var snapshot = await RecalculateAsync(2026, 12, new DateOnly(2026, 12, 17));

        Assert.Equal(0m, snapshot.DiasSaldoRiesgo);
        Assert.Equal(1m, snapshot.DiasNecesarios);
    }

    [Fact]
    public async Task Apertura_seguimiento_y_versionado_incluyen_cumplimiento_total_con_saldo_cero()
    {
        const string period = "2024-2025";
        const string link = "BUK:50000:2024-01-01";
        await SeedAccountAsync(2m, 0m, new DateOnly(2027, 1, 31), period, link);

        await using (var db = new IbrDbContext(_options))
        {
            var accrued = NewMovement(VacationMovementType.Devengo, 2m,
                new DateOnly(2024, 1, 1), period, link, 410);
            var consumed = NewMovement(VacationMovementType.Goce, -2m,
                new DateOnly(2026, 12, 2), period, link, 411, 37610);
            db.VacationMovements.AddRange(accrued, consumed);
            await db.SaveChangesAsync();
            db.VacationRequestAssignments.Add(Assignment(37610, consumed.Id, 2m, period, link));
            db.VacationRequests.Add(new VacationRequest
            {
                VacationId = 37610,
                EmployeeId = 50000,
                StartDate = new DateOnly(2026, 12, 2),
                EndDate = new DateOnly(2026, 12, 3),
                CalendarDays = 2m,
                WorkingDays = 2m,
                Status = "approved",
                RequiereAuditoria = false
            });
            db.VacationPlans.Add(new VacationPlan
            {
                EmployeeId = 50000,
                FechaInicioPropuesta = new DateOnly(2026, 12, 2),
                FechaFinPropuesta = new DateOnly(2026, 12, 3),
                DiasPropuestos = 2m,
                Estado = VacationPlanStatus.Confirmado,
                Origen = VacationPlanOrigin.BukIncorporado,
                SolicitudId = 37610
            });
            await db.SaveChangesAsync();
        }

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
        var service = new IndicatorSnapshotService(new TestDbContextFactory(_options), clock, new FakeSettings());
        var opening = await service.CaptureAsync(2026, 12, SnapshotMode.Apertura,
            captureDate: new DateOnly(2026, 12, 5));

        Assert.Equal(1, opening.Empleados);
        await using (var verifyOpening = new IbrDbContext(_options))
        {
            var snapshot = await verifyOpening.IndicatorSnapshots.AsNoTracking().SingleAsync(row =>
                row.EmployeeId == 50000 && row.Anio == 2026 && row.Mes == 12
                && row.CicloHito == "apertura" && row.CapturaVersion == 1);
            Assert.Equal(2m, snapshot.DiasNecesarios);
            Assert.Equal(2m, snapshot.DiasPlanificados);
            Assert.Equal(2m, snapshot.DiasRegistrados);
            Assert.Equal(2m, snapshot.DiasEjecutados);
        }

        var followup = await service.CaptureAsync(2026, 12, SnapshotMode.SeguimientoCiclo,
            captureDate: new DateOnly(2027, 1, 5), photoDate: new DateOnly(2027, 1, 5));
        Assert.Equal(1, followup.Empleados);
        await using (var verifyFollowup = new IbrDbContext(_options))
        {
            var snapshot = await verifyFollowup.IndicatorSnapshots.AsNoTracking().SingleAsync(row =>
                row.EmployeeId == 50000 && row.Anio == 2026 && row.Mes == 12
                && row.CicloHito == "seguimiento" && row.CapturaVersion == 1);
            Assert.Equal(2m, snapshot.DiasNecesarios);
            Assert.Equal(2m, snapshot.DiasPlanificados);
            Assert.Equal(2m, snapshot.DiasRegistrados);
            Assert.Equal(2m, snapshot.DiasEjecutados);
        }

        var versioning = new IndicatorOpeningVersionService(new TestDbContextFactory(_options), service,
            clock, new AllowWritesGuard());
        var versioned = await versioning.CaptureNextOpeningVersionAsync(
            2026, 12, expectedCurrentVersion: 1, allowOffSchedule: true);
        Assert.Equal(2, versioned.CaptureVersion);

        var controlView = await service.GetAsync(new IndicatorQuery(2026, 12, "ciclo"),
            0, unrestricted: true);
        var remunerationView = await service.GetAsync(new IndicatorQuery(2026, 12, "ciclo"),
            0, unrestricted: true, summaryOnly: true);
        Assert.Contains(controlView.Rows, row => row.EmployeeId == 50000);
        Assert.Equal(2m, controlView.Totales.Necesario);
        Assert.Equal(2m, controlView.Totales.CoberturaRiesgo);
        Assert.Equal(2m, controlView.Totales.Registrado);
        Assert.Equal(2m, controlView.Totales.Ejecutado);
        Assert.Equal(2m, remunerationView.Totales.Necesario);
        Assert.Equal(2m, remunerationView.Totales.CoberturaRiesgo);
        Assert.Equal(2m, remunerationView.Totales.Registrado);
        Assert.Equal(2m, remunerationView.Totales.Ejecutado);

        await using var verifyVersions = new IbrDbContext(_options);
        var versions = await verifyVersions.IndicatorSnapshots.AsNoTracking()
            .Where(row => row.EmployeeId == 50000 && row.Anio == 2026 && row.Mes == 12
                && row.CicloHito == "apertura" && row.VersionCalculo == 2)
            .OrderBy(row => row.CapturaVersion).ToListAsync();
        Assert.Equal(new short[] { 1, 2 }, versions.Select(row => row.CapturaVersion));
        Assert.All(versions, row => Assert.Equal(2m, row.DiasNecesarios));
    }

    [Fact]
    public async Task Consumo_atribuido_a_periodo_fuera_del_horizonte_no_se_reincorpora()
    {
        await using var db = new IbrDbContext(_options);
        const string period = "2024-2025";
        const string link = "BUK:50000:2024-01-01";
        await SeedAccountAsync(30m, 29m, new DateOnly(2027, 5, 31), period, link);
        var accrued = NewMovement(VacationMovementType.Devengo, 30m, new DateOnly(2024, 1, 1), period, link, 500);
        var consumed = NewMovement(VacationMovementType.Goce, -1m, new DateOnly(2026, 12, 16), period, link, 501, 37604);
        db.VacationMovements.AddRange(accrued, consumed);
        await db.SaveChangesAsync();
        db.VacationRequestAssignments.Add(Assignment(37604, consumed.Id, 1m, period, link));
        await AddRequestAsync(37604, new DateOnly(2026, 12, 16), new DateOnly(2026, 12, 16), 1m);
        await db.SaveChangesAsync();

        var snapshot = await RecalculateAsync(2026, 12, new DateOnly(2026, 12, 17));

        Assert.Equal(0m, snapshot.DiasNecesarios);
    }

    [Fact]
    public async Task Recalculo_de_varios_meses_reutiliza_planes_y_solicitudes()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = 50000, Period = "2026-2027", BagType = VacationLedgerCategory.Legales,
                MaxUseDate = new DateOnly(2027, 12, 31), PendingBalance = 20m,
                CalculatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
            });
            seed.VacationRequests.Add(new VacationRequest
            {
                VacationId = 7001, EmployeeId = 50000,
                StartDate = new DateOnly(2027, 1, 10), EndDate = new DateOnly(2027, 1, 14),
                CalendarDays = 5m, WorkingDays = 5m, Status = "approved", RequiereAuditoria = false
            });
            seed.VacationPlans.Add(new VacationPlan
            {
                EmployeeId = 50000, FechaInicioPropuesta = new DateOnly(2027, 1, 10),
                FechaFinPropuesta = new DateOnly(2027, 1, 14), DiasPropuestos = 5m,
                Estado = VacationPlanStatus.Confirmado, Origen = VacationPlanOrigin.BukIncorporado,
                SolicitudId = 7001
            });
            await seed.SaveChangesAsync();
        }

        _interceptor.Reset();
        var service = new IndicatorSnapshotService(
            new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero)),
            new FakeSettings());

        var results = await service.RecalcularEmpleadoMesesAsync(50000,
            [(2026, 12), (2027, 1), (2027, 2)]);

        Assert.Equal([true, true, true], results);
        Assert.Equal(1, _interceptor.CountContaining("Planificacion_Vacaciones"));
        Assert.Equal(1, _interceptor.CountContaining("Solicitudes_Vacaciones"));
        await using var verify = new IbrDbContext(_options);
        Assert.Equal(4, await verify.IndicatorSnapshots.CountAsync(row => row.EmployeeId == 50000
            && row.CicloHito == "operativo" && row.VersionCalculo == 1));
    }

    [Fact]
    public async Task Nuevos_dias_ganados_se_suman_al_saldo_pero_no_a_la_apertura()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.LedgerFinales.AddRange(
                new VacationLedgerFinal
                {
                    EmployeeId = 50000,
                    Period = "2025-2026",
                    BagType = VacationLedgerCategory.Legales,
                    MaxUseDate = new DateOnly(2027, 1, 31),
                    PendingBalance = 20m,
                    CalculatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new VacationLedgerFinal
                {
                    EmployeeId = 50000,
                    Period = "2026-2027",
                    PeriodStartDate = new DateOnly(2026, 12, 15),
                    BagType = VacationLedgerCategory.Legales,
                    MaxUseDate = new DateOnly(2027, 12, 31),
                    EarnedDays = 10m,
                    PendingBalance = 10m,
                    CalculatedAt = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc)
                });
            await seed.SaveChangesAsync();
        }

        var service = new IndicatorSnapshotService(
            new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)),
            new FakeSettings());
        Assert.True(await service.RecalcularEmpleadoAsync(50000, 2026, 12));

        await using var db = new IbrDbContext(_options);
        var snapshot = await db.IndicatorSnapshots.AsNoTracking()
            .SingleAsync(item => item.EmployeeId == 50000 && item.Anio == 2026 && item.Mes == 12);
        Assert.Equal(20m, snapshot.DiasNecesarios);
        Assert.Equal(20m, snapshot.DiasSaldoRiesgo);
        Assert.Equal(20m, snapshot.DiasNecesariosDevengo);
        Assert.Equal(30m, snapshot.DiasSaldoDevengo);
        Assert.Equal(0m, snapshot.DiasTruncosExcluidos);
    }

    [Fact]
    public async Task Freeze_en_enero_excluye_vencidos_y_preserva_diciembre()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.LedgerFinales.AddRange(
                new VacationLedgerFinal
                {
                    EmployeeId = 50000,
                    Period = "2024-2025",
                    BagType = VacationLedgerCategory.LegalesVencidas,
                    MaxUseDate = new DateOnly(2026, 11, 30),
                    PendingBalance = 3m,
                    CalculatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new VacationLedgerFinal
                {
                    EmployeeId = 50000,
                    Period = "2025-2026",
                    BagType = VacationLedgerCategory.Legales,
                    MaxUseDate = new DateOnly(2027, 1, 31),
                    PendingBalance = 27m,
                    TruncatedDays = 5m,
                    CalculatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
                });
            await seed.SaveChangesAsync();
        }

        var carry = new IndicatorSnapshotService(
            new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero)),
            new FakeSettings());
        await carry.RecalcularEmpleadoAsync(50000, 2026, 12, overwriteClosed: true);

        var freezePolicy = new FakePolicyService(ExpiredDaysPolicy.Freeze);
        var freeze = new IndicatorSnapshotService(
            new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero)),
            new FakeSettings(),
            freezePolicy);
        var updated = await freeze.RecalcularEmpleadoAsync(50000, 2027, 1, overwriteClosed: true);

        Assert.True(updated);
        await using var db = new IbrDbContext(_options);
        var december = await db.IndicatorSnapshots.AsNoTracking()
            .SingleAsync(item => item.EmployeeId == 50000 && item.Anio == 2026 && item.Mes == 12);
        var january = await db.IndicatorSnapshots.AsNoTracking()
            .SingleAsync(item => item.EmployeeId == 50000 && item.Anio == 2027 && item.Mes == 1);
        Assert.Equal(25m, december.DiasNecesarios);
        Assert.Equal("C", december.PoliticaVencidos);
        // Enero Freeze: 27 âˆ’ 5 truncos = 22 dÃ­as por vencer; los 3 vencidos legales quedan excluidos.
        Assert.Equal(22m, january.DiasNecesarios);
        Assert.Equal(22m, january.DiasSaldoDevengo);
        Assert.Equal(3m, january.DiasExcluidosPolitica);
        Assert.Equal("F", january.PoliticaVencidos);
    }

    [Fact]
    public async Task Recalculo_operativo_preserva_el_mes_cerrado()
    {
        var service = new IndicatorSnapshotService(
            new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero)),
            new FakeSettings());

        var updated = await service.RecalcularEmpleadoAsync(
            employeeId: 50000, anio: 2026, mes: 10, overwriteClosed: false);

        Assert.False(updated);
        await using var db = new IbrDbContext(_options);
        var snapshot = await db.IndicatorSnapshots.AsNoTracking()
            .SingleAsync(item => item.EmployeeId == 50000 && item.Anio == 2026 && item.Mes == 10);
        Assert.Equal(99m, snapshot.DiasNecesarios);
    }

    [Fact]
    public async Task Mes_cerrado_no_carga_ledger_ni_dependencias()
    {
        // Diciembre 2026 es el primer mes vÃ¡lido; con el reloj en enero 2027 queda cerrado.
        await using (var seed = new IbrDbContext(_options))
        {
            seed.IndicatorSnapshots.Add(new IndicatorSnapshot
            {
                Anio = 2026,
                Mes = 12,
                EmployeeId = 50000,
                DiasNecesarios = 99m,
                Cerrado = true,
                ActualizadoEn = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            });
            await seed.SaveChangesAsync();
        }

        _interceptor.Reset();
        var service = new IndicatorSnapshotService(
            new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero)),
            new FakeSettings());

        var updated = await service.RecalcularEmpleadoAsync(
            employeeId: 50000, anio: 2026, mes: 12, overwriteClosed: false);

        Assert.False(updated);
        Assert.Equal(0, _interceptor.CountContaining("Vacaciones_LedgerFinal"));
        Assert.Equal(0, _interceptor.CountContaining("Vacaciones_Definitions"));
        Assert.Equal(0, _interceptor.CountContaining("Planificacion_Vacaciones"));
        Assert.Equal(0, _interceptor.CountContaining("Solicitudes_Vacaciones"));
        // Solo la lectura del empleado y la del snapshot; ninguna dependencia pesada.
        Assert.InRange(_interceptor.TotalCount, 1, 3);
    }

    [Fact]
    public async Task Linea_base_persiste_manifiesto_y_detalle_y_bloquea_hito_sin_baseline()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.LedgerFinales.AddRange(
                new VacationLedgerFinal { EmployeeId = 50000, Period = "2024-2025", BagType = VacationLedgerCategory.Legales,
                    MaxUseDate = new DateOnly(2026, 12, 14), PendingBalance = 1.125m,
                    CalculatedAt = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc) },
                new VacationLedgerFinal { EmployeeId = 50000, Period = "2025-2026", BagType = VacationLedgerCategory.Legales,
                    MaxUseDate = new DateOnly(2026, 12, 31), PendingBalance = 2m,
                    CalculatedAt = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc) },
                new VacationLedgerFinal { EmployeeId = 50000, Period = "2026-2027", BagType = VacationLedgerCategory.Legales,
                    MaxUseDate = new DateOnly(2027, 3, 31), PendingBalance = 4.3333m,
                    CalculatedAt = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc) });
            await seed.SaveChangesAsync();
        }

        var service = new IndicatorSnapshotService(new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero)), new FakeSettings());
        var result = await service.CaptureAsync(2027, 1, SnapshotMode.Apertura, captureDate: new DateOnly(2026, 12, 15), allowOffSchedule: true);

        Assert.Equal(1, result.Empleados);
        await using var db = new IbrDbContext(_options);
        var manifest = await db.IndicatorCaptureManifests.SingleAsync();
        var snapshot = await db.IndicatorSnapshots.SingleAsync(x => x.CicloHito == "apertura");
        var details = await db.IndicatorSnapshotNeedDetails.Where(x => x.SnapshotId == snapshot.SnapshotId).ToListAsync();
        Assert.True(manifest.Finalizada);
        Assert.Equal(1, manifest.UniversoEsperado);
        Assert.Equal(1, manifest.FilasCapturadas);
        Assert.Equal(new DateOnly(2026, 12, 15), manifest.FechaReferencia);
        Assert.Equal(1.125m, snapshot.DiasNecesariosVencidos);
        Assert.Equal(4.3333m, snapshot.DiasNecesariosPorVencer);
        Assert.Equal(2m, snapshot.DiasNecesariosTransicion);
        Assert.Equal(2, details.Count);
        Assert.Equal(5.4583m, details.Sum(x => x.DiasNecesarios));
    }

    [Fact]
    public async Task Cierre_sin_apertura_no_persiste_snapshot()
    {
        var service = new IndicatorSnapshotService(new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2027, 2, 5, 12, 0, 0, TimeSpan.Zero)), new FakeSettings());

        var result = await service.CaptureAsync(2027, 1, SnapshotMode.CierreCiclo);

        Assert.Equal(0, result.Empleados);
        await using var db = new IbrDbContext(_options);
        Assert.Empty(await db.IndicatorCaptureManifests.ToListAsync());
        Assert.Empty(await db.IndicatorSnapshots.Where(x => x.CicloHito == "cierre").ToListAsync());
    }

    [Fact]
    public async Task Fallo_al_insertar_snapshot_revierte_manifest_y_reintento_completa_foto()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = 50000, Period = "2026-2027", BagType = VacationLedgerCategory.Legales,
                MaxUseDate = new DateOnly(2027, 3, 31), PendingBalance = 5m,
                CalculatedAt = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc)
            });
            await seed.SaveChangesAsync();
        }
        _interceptor.FailNextSnapshotInsert();
        var service = new IndicatorSnapshotService(new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero)), new FakeSettings());

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => service.CaptureAsync(2027, 1, SnapshotMode.Apertura, captureDate: new DateOnly(2026, 12, 15), allowOffSchedule: true));
        await using (var afterFailure = new IbrDbContext(_options))
        {
            Assert.Empty(await afterFailure.IndicatorCaptureManifests.ToListAsync());
            Assert.Empty(await afterFailure.IndicatorSnapshots.Where(x => x.CicloHito == "apertura").ToListAsync());
        }

        var retry = await service.CaptureAsync(2027, 1, SnapshotMode.Apertura, captureDate: new DateOnly(2026, 12, 15), allowOffSchedule: true);
        Assert.Equal(1, retry.Empleados);
        await using var afterRetry = new IbrDbContext(_options);
        Assert.True((await afterRetry.IndicatorCaptureManifests.SingleAsync()).Finalizada);
        Assert.Single(await afterRetry.IndicatorSnapshots.Where(x => x.CicloHito == "apertura").ToListAsync());
        var repeated = await service.CaptureAsync(2027, 1, SnapshotMode.Apertura, captureDate: new DateOnly(2026, 12, 15), allowOffSchedule: true);
        Assert.Equal(0, repeated.Empleados);
        Assert.Single(await afterRetry.IndicatorSnapshots.Where(x => x.CicloHito == "apertura").ToListAsync());
    }

    [Fact]
    public async Task Ciclo_sin_colaboradores_criticos_puede_finalizar_con_universo_cero()
    {
        await using (var db = new IbrDbContext(_options))
        {
            var employee = await db.Employees.SingleAsync(x => x.EmployeeId == 50000);
            employee.Status = "inactivo";
            await db.SaveChangesAsync();
        }
        var service = new IndicatorSnapshotService(new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero)), new FakeSettings());

        var result = await service.CaptureAsync(2027, 1, SnapshotMode.Apertura, captureDate: new DateOnly(2026, 12, 15), allowOffSchedule: true);

        Assert.Equal(0, result.Empleados);
        await using var verify = new IbrDbContext(_options);
        var manifest = await verify.IndicatorCaptureManifests.SingleAsync();
        Assert.True(manifest.Finalizada);
        Assert.Equal(0, manifest.UniversoEsperado);
        Assert.Equal(0, manifest.FilasCapturadas);
    }

    [Fact]
    public async Task Cierre_ciclo_usa_obligacion_congelada_aunque_cambie_el_saldo()
    {
        int ledgerId;
        await using (var seed = new IbrDbContext(_options))
        {
            var ledger = new VacationLedgerFinal
            {
                EmployeeId = 50000, Period = "2026-2027", BagType = VacationLedgerCategory.Legales,
                MaxUseDate = new DateOnly(2027, 3, 31), PendingBalance = 5m,
                CalculatedAt = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc)
            };
            seed.LedgerFinales.Add(ledger);
            await seed.SaveChangesAsync();
            ledgerId = ledger.Id;
        }

        var baselineService = new IndicatorSnapshotService(new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero)), new FakeSettings());
        await baselineService.CaptureAsync(2027, 1, SnapshotMode.Apertura, captureDate: new DateOnly(2026, 12, 15), allowOffSchedule: true);
        await using (var mutate = new IbrDbContext(_options))
        {
            var ledger = await mutate.LedgerFinales.SingleAsync(x => x.Id == ledgerId);
            ledger.PendingBalance = 100m;
            ledger.MaxUseDate = new DateOnly(2027, 4, 30);
            await mutate.SaveChangesAsync();
        }

        var closeService = new IndicatorSnapshotService(new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2027, 4, 5, 12, 0, 0, TimeSpan.Zero)), new FakeSettings());
        var result = await closeService.CaptureAsync(2027, 1, SnapshotMode.CierreCiclo);

        Assert.Equal(1, result.Empleados);
        await using var verify = new IbrDbContext(_options);
        var planningClose = await verify.IndicatorSnapshots.SingleAsync(x => x.CicloHito == "cierre");
        Assert.Equal(5m, planningClose.DiasNecesarios);
        Assert.Equal(5m, planningClose.DiasNecesariosPorVencer);
        Assert.Equal(1, await verify.IndicatorSnapshotNeedDetails.CountAsync(x => x.LedgerId == ledgerId));
    }

    private sealed class CountingCommandInterceptor : DbCommandInterceptor
    {
        private readonly List<string> _commands = [];
        private int _failNextSnapshotInsert;

        public void FailNextSnapshotInsert() => Interlocked.Exchange(ref _failNextSnapshotInsert, 1);

        public int TotalCount
        {
            get
            {
                lock (_commands)
                {
                    return _commands.Count;
                }
            }
        }

        public void Reset()
        {
            lock (_commands)
            {
                _commands.Clear();
            }
        }

        public int CountContaining(string token)
        {
            lock (_commands)
            {
                return _commands.Count(text => text.Contains(token, StringComparison.OrdinalIgnoreCase));
            }
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Record(command);
            ThrowIfRequested(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            ThrowIfRequested(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Record(command);
            ThrowIfRequested(command);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            ThrowIfRequested(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Record(command);
            ThrowIfRequested(command);
            return base.ScalarExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            ThrowIfRequested(command);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void ThrowIfRequested(DbCommand command)
        {
            if (command.CommandText.Contains("Indicadores_Snapshot_Mensual", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.TrimStart().StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)
                && Interlocked.Exchange(ref _failNextSnapshotInsert, 0) == 1)
                throw new InvalidOperationException("Synthetic failure while persisting an indicator snapshot.");
        }

        private void Record(DbCommand command)
        {
            lock (_commands)
            {
                _commands.Add(command.CommandText);
            }
        }
    }

    private async Task SeedAccountAsync(decimal earned, decimal pending, DateOnly maxUse, string period, string link)
    {
        await using var db = new IbrDbContext(_options);
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 50000,
            Period = period,
            PeriodStartDate = new DateOnly(2024, 1, 1),
            PeriodEndDate = new DateOnly(2024, 12, 31),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = earned,
            TakenDays = earned - pending,
            PendingBalance = pending,
            MaxUseDate = maxUse,
            VinculoLaboralId = link,
            EarningPeriodId = period,
            IsCurrent = true,
            CalculatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
        });
        await db.SaveChangesAsync();
    }

    private Task AddRequestAsync(int vacationId, DateOnly start, DateOnly end, decimal days)
    {
        return AddRequestCoreAsync(vacationId, start, end, days);
    }

    private async Task AddRequestCoreAsync(int vacationId, DateOnly start, DateOnly end, decimal days)
    {
        await using var db = new IbrDbContext(_options);
        db.VacationRequests.Add(new VacationRequest
        {
            VacationId = vacationId,
            EmployeeId = 50000,
            StartDate = start,
            EndDate = end,
            CalendarDays = days,
            WorkingDays = days,
            Status = "approved",
            RequiereAuditoria = false
        });
        await db.SaveChangesAsync();
    }

    private static VacationMovement NewMovement(
        string type, decimal days, DateOnly date, string period, string link, int key,
        int? vacationId = null) => new()
    {
        EmployeeId = 50000,
        Type = type,
        Bag = VacationMovementBag.Legales,
        Period = period,
        EarningPeriodId = period,
        VinculoLaboralId = link,
        Date = date,
        Days = days,
        State = VacationMovementState.Vigente,
        ReferenceType = vacationId.HasValue ? "Vacation" : "Test",
        ReferenceId = vacationId,
        CreatedAt = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc),
        PostingKey = $"IndicatorTest:50000:{key}"
    };

    private static VacationRequestAssignment Assignment(
        int vacationId, int movementId, decimal days, string period, string link) => new()
    {
        VacationId = vacationId,
        MovementId = movementId,
        Bag = VacationMovementBag.Legales,
        Period = period,
        EarningPeriodId = period,
        VinculoLaboralId = link,
        Days = days,
        CreatedAt = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc)
    };

    private async Task<IndicatorSnapshot> RecalculateAsync(int year, int month, DateOnly today)
    {
        var service = new IndicatorSnapshotService(
            new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero)),
            new FakeSettings());
        Assert.True(await service.RecalcularEmpleadoAsync(50000, year, month, overwriteClosed: true));
        await using var db = new IbrDbContext(_options);
        return await db.IndicatorSnapshots.AsNoTracking()
            .SingleAsync(item => item.EmployeeId == 50000 && item.Anio == year && item.Mes == month);
    }

    private sealed class FakePolicyService(ExpiredDaysPolicy policy) : IExpiredDaysPolicyService
    {
        public ExpiredDaysPolicy GetForMonth(YearMonth month) => policy;

        public void Invalidate()
        {
        }
    }

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 60);

        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }
}
