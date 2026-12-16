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
using Xunit;

namespace Ibr.Tests;

/// <summary>
/// El refresco operativo de snapshots (guardar/cancelar plan, sync BUK) no debe reescribir un mes
/// cerrado; solo un recÃ¡lculo histÃ³rico explÃ­cito puede hacerlo.
/// </summary>
public sealed class IndicatorSnapshotRefreshTests : IAsyncLifetime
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
        // Abajo: 3 vencidos + 22 por vencer, menos 5 truncos = 20 elegibles. El goce de 8
        // reconstruye la apertura: riesgo 3 + 22 + 8 = 33; saldo elegible actual = 20.
        Assert.Equal(33m, snapshot.DiasNecesarios);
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
        Assert.Equal(33m, laterSnapshot.DiasNecesarios);
        Assert.Equal(33m, laterSnapshot.DiasNecesariosDevengo);
        Assert.Equal(25m, laterSnapshot.DiasSaldoRiesgo);
        Assert.Equal(25m, laterSnapshot.DiasSaldoDevengo);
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
