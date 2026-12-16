using Ibr.Application.Ceses;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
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
    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 11, 19, 8, 0, 0, TimeSpan.Zero));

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
            HireDate = new DateOnly(2020, 8, 1),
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
            IsCurrent = true,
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
    public async Task SyncAsync_does_not_project_requests_for_inactive_employees()
    {
        const int inactiveEmployeeId = 15237;
        await using (var db = new IbrDbContext(_options))
        {
            db.Employees.Add(new Employee
            {
                EmployeeId = inactiveEmployeeId,
                CompanyId = 2,
                FullName = "Colaborador inactivo",
                Email = "inactivo@example.test",
                Status = "inactivo",
                HireDate = new DateOnly(2024, 7, 1),
                FechaCese = new DateOnly(2026, 10, 31),
            });
            await db.SaveChangesAsync();
        }

        _client.Requests = [BukRequest(
            90152, inactiveEmployeeId, "2026-11-20", "2026-11-20", "approved", "2026-11-10")];
        _client.Available[6887] = Available(6887);

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(1, result.Requests);
        Assert.Equal(0, result.ProjectionBlocked);
        Assert.DoesNotContain(inactiveEmployeeId, _client.EarnedCalls);
        Assert.Null(result.ProjectionBlockedIds);
        await using var verification = new IbrDbContext(_options);
        Assert.True(await verification.VacationRequests.AnyAsync(row => row.VacationId == 90152));
        Assert.False(await verification.VacationMovements.AnyAsync(row => row.EmployeeId == inactiveEmployeeId));
    }

    [Fact]
    public async Task SyncAsync_full_pass_persists_regular_compensated_and_proportional_history()
    {
        await CreateService().SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var rows = await db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887)
            .OrderBy(row => row.PeriodStartDate)
            .ToListAsync();

        // La pasada completa espeja todo el feed: regular consolidado y compensaciones históricas.
        var regular = Assert.Single(rows, row => !row.IsProportional && !row.Compensated);
        Assert.Equal(new DateOnly(2024, 8, 1), regular.PeriodStartDate);
        Assert.Equal(30m, regular.EarnedDays);

        var compensadas = rows.Where(row => row.Compensated).OrderBy(row => row.PeriodStartDate).ToList();
        Assert.Equal(2, compensadas.Count);
        Assert.Equal(new DateOnly(2025, 8, 1), compensadas[0].PeriodStartDate);
        Assert.Equal(5m, compensadas[0].EarnedDays);
        Assert.Equal(new DateOnly(2026, 8, 1), compensadas[1].PeriodStartDate);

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
        var legales = await db.LedgerFinales.SingleAsync(row =>
            row.EmployeeId == 6887
            && row.Period == "2026-2027"
            && row.BagType == VacationLedgerCategory.Legales
            && row.IsCurrent);
        Assert.Equal(26.5m, legales.TruncatedDays);
        Assert.Equal(26.5m, legales.PendingBalance);

        Assert.Equal(26.5m, await db.VacationMovements
            .Where(movement => movement.EmployeeId == 6887
                               && movement.State == VacationMovementState.Vigente
                               && movement.Type == VacationMovementType.Truncas
                               && movement.Bag == VacationMovementBag.Truncas)
            .SumAsync(movement => movement.Days));
    }

    [Fact]
    public async Task SyncAsync_preserva_grupo_historico_3_mas_27_y_actualiza_truncas_independientes()
    {
        await using (var db = new IbrDbContext(_options))
        {
            db.PeriodosApiBuk.AddRange(
                new VacationApiBuk
                {
                    EmployeeId = 6887, VacationDefinitionId = 8, PeriodStartDate = new DateOnly(2020, 8, 1),
                    PeriodEndDate = new DateOnly(2021, 7, 31), EarnedDays = 3m, SyncedAt = Clock.GetUtcNow().UtcDateTime,
                },
                new VacationApiBuk
                {
                    EmployeeId = 6887, VacationDefinitionId = 8, PeriodStartDate = new DateOnly(2020, 8, 1),
                    PeriodEndDate = new DateOnly(2021, 7, 31), EarnedDays = 27m, SyncedAt = Clock.GetUtcNow().UtcDateTime,
                });
            await db.SaveChangesAsync();
        }

        var ambiguousIds = await ReadAsync(db => db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887 && row.PeriodStartDate == new DateOnly(2020, 8, 1))
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.EarnedDays }).ToListAsync());
        _client.Earned =
        [
            Earned(8, "2020-08-01", 3m), Earned(8, "2020-08-01", 27m),
            Earned(8, "2024-08-01", 29m),
            Earned(8, "2026-08-01", 25m, proportional: true),
        ];

        var first = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(1, first.AmbiguousEmployees);
        Assert.Equal(1, first.AmbiguousGroupsPreserved);
        Assert.Equal("6887", first.AmbiguousEmployeeIds);
        Assert.Equal(0, first.NewAmbiguousGroups);
        Assert.Equal(0, first.ChangedAmbiguousGroups);
        Assert.Equal(2, first.IndependentGroupsUpdated);
        Assert.Equal(0, first.Failed);
        var afterFirst = await ReadAsync(db => db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887 && row.PeriodStartDate == new DateOnly(2020, 8, 1))
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.EarnedDays }).ToListAsync());
        Assert.Equal(ambiguousIds.Select(row => (row.Id, row.EarnedDays)),
            afterFirst.Select(row => (row.Id, row.EarnedDays)));
        Assert.Equal(29m, await ReadAsync(db => db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887 && row.PeriodStartDate == new DateOnly(2024, 8, 1))
            .Select(row => row.EarnedDays).SingleAsync()));
        Assert.Equal(25m, await ReadAsync(db => db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887 && row.IsProportional)
            .Select(row => row.EarnedDays).SingleAsync()));
        Assert.Equal(1, await ReadAsync(db => db.PeriodosApiBuk.CountAsync(row =>
            row.EmployeeId == 6887 && row.PeriodStartDate == new DateOnly(2025, 8, 1)))); // Ausencia no borra historial en una actualización parcial.
        Assert.Equal(25m, await ReadAsync(db => db.VacationMovements
            .Where(row => row.EmployeeId == 6887 && row.Bag == VacationMovementBag.Truncas
                          && row.Type == VacationMovementType.Truncas && row.State == VacationMovementState.Vigente)
            .SumAsync(row => row.Days)));
        Assert.Equal(1, first.LedgerUpdated); // La ambigüedad histórica no bloquea la trunca actual inequívoca.
        Assert.Equal(0, await ReadAsync(db => db.VacationClosures.CountAsync(row => row.EmployeeId == 6887)));
        Assert.Equal(25m, await ReadAsync(db => db.LedgerFinales
            .Where(row => row.EmployeeId == 6887 && row.Period == "2026-2027" && row.BagType == VacationLedgerCategory.Legales)
            .Select(row => row.TruncatedDays).SingleAsync())); // C4 refleja el movimiento proveniente de V2.

        var movementCount = await ReadAsync(db => db.VacationMovements.CountAsync(row => row.EmployeeId == 6887));
        var second = await CreateService().SyncAsync(connectionId: 1);
        Assert.Equal(0, second.ChangedAmbiguousGroups);
        Assert.Equal(0, second.IndependentGroupsUpdated);
        Assert.Equal(movementCount, await ReadAsync(db => db.VacationMovements.CountAsync(row => row.EmployeeId == 6887)));
    }

    [Fact]
    public async Task SyncAsync_preserva_grupo_historico_30_mas_30_sin_reconocer_derecho_adicional()
    {
        await using (var db = new IbrDbContext(_options))
        {
            db.PeriodosApiBuk.AddRange(
                new VacationApiBuk
                {
                    EmployeeId = 6887, VacationDefinitionId = 8, PeriodStartDate = new DateOnly(2018, 10, 10),
                    PeriodEndDate = new DateOnly(2019, 10, 9), EarnedDays = 30m, SyncedAt = Clock.GetUtcNow().UtcDateTime,
                },
                new VacationApiBuk
                {
                    EmployeeId = 6887, VacationDefinitionId = 8, PeriodStartDate = new DateOnly(2018, 10, 10),
                    PeriodEndDate = new DateOnly(2019, 10, 9), EarnedDays = 30m, SyncedAt = Clock.GetUtcNow().UtcDateTime,
                });
            await db.SaveChangesAsync();
        }
        var before = await ReadAsync(db => db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887 && row.PeriodStartDate == new DateOnly(2018, 10, 10))
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.EarnedDays }).ToListAsync());
        _client.Earned = [Earned(8, "2018-10-10", 30m), Earned(8, "2018-10-10", 30m)];

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(1, result.AmbiguousEmployees);
        Assert.Equal(0, result.NewAmbiguousGroups);
        Assert.Equal(0, result.ChangedAmbiguousGroups);
        Assert.Equal(0, result.Failed);
        var after = await ReadAsync(db => db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887 && row.PeriodStartDate == new DateOnly(2018, 10, 10))
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.EarnedDays }).ToListAsync());
        Assert.Equal(before.Select(row => (row.Id, row.EarnedDays)), after.Select(row => (row.Id, row.EarnedDays)));
        Assert.Equal(0m, await ReadAsync(db => db.VacationMovements
            .Where(row => row.EmployeeId == 6887 && row.EarningPeriodId == "2018-2019")
            .SumAsync(row => row.Days)));
    }

    [Fact]
    public async Task SyncAsync_grupo_ambiguo_nuevo_se_registra_sin_crear_identidad_arbitraria()
    {
        _client.Earned = [Earned(8, "2019-08-01", 3m), Earned(8, "2019-08-01", 27m)];

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(1, result.AmbiguousEmployees);
        Assert.Equal(1, result.NewAmbiguousGroups);
        Assert.Equal(0, result.ChangedAmbiguousGroups);
        Assert.Equal(0, await ReadAsync(db => db.PeriodosApiBuk.CountAsync(row =>
            row.EmployeeId == 6887 && row.PeriodStartDate == new DateOnly(2019, 8, 1))));
        Assert.Equal(0m, await ReadAsync(db => db.VacationMovements
            .Where(row => row.EmployeeId == 6887 && row.EarningPeriodId == "2019-2020")
            .SumAsync(row => row.Days)));
    }

    [Fact]
    public async Task SyncAsync_registra_cambio_en_grupo_ambiguo_sin_modificar_sus_filas_locales()
    {
        await using (var db = new IbrDbContext(_options))
        {
            db.PeriodosApiBuk.AddRange(
                new VacationApiBuk
                {
                    EmployeeId = 6887, VacationDefinitionId = 8, PeriodStartDate = new DateOnly(2020, 8, 1),
                    PeriodEndDate = new DateOnly(2021, 7, 31), EarnedDays = 3m, SyncedAt = Clock.GetUtcNow().UtcDateTime,
                },
                new VacationApiBuk
                {
                    EmployeeId = 6887, VacationDefinitionId = 8, PeriodStartDate = new DateOnly(2020, 8, 1),
                    PeriodEndDate = new DateOnly(2021, 7, 31), EarnedDays = 27m, SyncedAt = Clock.GetUtcNow().UtcDateTime,
                });
            await db.SaveChangesAsync();
        }
        var before = await ReadAsync(db => db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887 && row.PeriodStartDate == new DateOnly(2020, 8, 1))
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.EarnedDays }).ToListAsync());
        _client.Earned = [Earned(8, "2020-08-01", 4m), Earned(8, "2020-08-01", 27m)];

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(1, result.ChangedAmbiguousGroups);
        var after = await ReadAsync(db => db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887 && row.PeriodStartDate == new DateOnly(2020, 8, 1))
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.EarnedDays }).ToListAsync());
        Assert.Equal(before.Select(row => (row.Id, row.EarnedDays)), after.Select(row => (row.Id, row.EarnedDays)));
    }

    [Fact]
    public async Task SyncAsync_feed_vacio_con_historial_preserva_evidencia_y_omite_motores_contables()
    {
        var before = await ReadAsync(db => db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887).OrderBy(row => row.Id)
            .Select(row => new { row.Id, row.EarnedDays }).ToListAsync());
        _client.Earned = [];

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(1, result.EmptyFeedsWithHistory);
        Assert.Equal("6887", result.EmptyFeedsWithHistoryIds);
        Assert.Equal(0, result.Failed);
        var after = await ReadAsync(db => db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887).OrderBy(row => row.Id)
            .Select(row => new { row.Id, row.EarnedDays }).ToListAsync());
        Assert.Equal(before.Select(row => (row.Id, row.EarnedDays)), after.Select(row => (row.Id, row.EarnedDays)));
        Assert.Equal(0, await ReadAsync(db => db.VacationClosures.CountAsync(row => row.EmployeeId == 6887)));
    }

    [Fact]
    public async Task SyncAsync_feed_vacio_de_ingreso_reciente_sin_historial_es_exitoso_sin_cambios()
    {
        await using (var db = new IbrDbContext(_options))
        {
            var previous = await db.Employees.SingleAsync(row => row.EmployeeId == 6887);
            previous.Status = "inactivo";
            await db.SaveChangesAsync();
        }
        const int newHireId = 19991;
        await AddActiveEmployeeAsync(newHireId, "Ingreso reciente", new DateOnly(2026, 11, 18));
        _client.Earned = [];

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(1, result.EmptyValidFeeds);
        Assert.Equal(0, result.EmptyFeedsWithHistory);
        Assert.Equal(0, result.Failed);
        Assert.Equal(0, await ReadAsync(db => db.PeriodosApiBuk.CountAsync(row => row.EmployeeId == newHireId)));
        Assert.Equal(0, await ReadAsync(db => db.VacationMovements.CountAsync(row => row.EmployeeId == newHireId)));
        Assert.Equal(0, await ReadAsync(db => db.LedgerFinales.CountAsync(row => row.EmployeeId == newHireId)));
    }

    [Fact]
    public async Task SyncAsync_cancelacion_durante_persistencia_no_confirma_lote_parcial()
    {
        var interceptor = new BlockingEarnedSaveInterceptor();
        _options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(interceptor)
            .Options;
        var before = await ReadAsync(db => db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887).OrderBy(row => row.Id)
            .Select(row => new { row.Id, row.EarnedDays }).ToListAsync());
        using var cts = new CancellationTokenSource();
        var execution = CreateService().SyncAsync(1, cts.Token);

        await interceptor.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);

        var after = await ReadAsync(db => db.PeriodosApiBuk
            .Where(row => row.EmployeeId == 6887).OrderBy(row => row.Id)
            .Select(row => new { row.Id, row.EarnedDays }).ToListAsync());
        Assert.Equal(before.Select(row => (row.Id, row.EarnedDays)), after.Select(row => (row.Id, row.EarnedDays)));
    }
    [Fact]
    public async Task SyncAsync_incorpora_un_ingreso_nuevo_al_Ledger_V2_desde_evidencia_Buk()
    {
        const int employeeId = 7311;
        await SeedEmployeeAsync(employeeId, "Ingreso Ledger V2", new DateOnly(2026, 8, 1));
        _client.Earned =
        [
            Earned(8, "2026-08-01", 30m),
            Earned(8, "2026-08-01", 2.5m, proportional: true),
        ];

        var service = CreateService();
        await service.SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var rows = await db.VacationMovements
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente)
            .OrderBy(movement => movement.Type)
            .ToListAsync();

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal("BUK:7311:2026-08-01", row.VinculoLaboralId);
            Assert.Equal("2026-2027", row.EarningPeriodId);
            Assert.Equal(VacationMovementSource.Buk, row.SourceSystem);
        });
        Assert.Contains(rows, row => row.Type == VacationMovementType.Devengo
                                     && row.Bag == VacationMovementBag.Legales
                                     && row.Days == 30m);
        Assert.Contains(rows, row => row.Type == VacationMovementType.Truncas
                                     && row.Bag == VacationMovementBag.Truncas
                                     && row.Days == 2.5m);

        Assert.Equal(2, await db.LedgerFinales.CountAsync(row =>
            row.EmployeeId == employeeId && row.Period == "2026-2027"));

        // Idempotente: no duplica períodos/movimientos.
        await service.SyncAsync(connectionId: 1);
        await using var replay = new IbrDbContext(_options);
        Assert.Equal(2, await replay.VacationMovements.CountAsync(row =>
            row.EmployeeId == employeeId && row.State == VacationMovementState.Vigente));
        Assert.Equal(2, await replay.LedgerFinales.CountAsync(row =>
            row.EmployeeId == employeeId && row.Period == "2026-2027"));
    }

    [Fact]
    public async Task SyncAsync_incorpora_reingreso_sin_tocar_el_vinculo_anterior()
    {
        const int employeeId = 7312;
        await SeedEmployeeAsync(employeeId, "Reingreso Ledger V2", new DateOnly(2026, 8, 1));
        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales,
                Period = "2020-2021",
                Date = new DateOnly(2020, 8, 1),
                Days = 30m,
                ReferenceType = VacationMovementReference.Manual,
                State = VacationMovementState.Vigente,
                CreatedBy = "tester",
                CreatedAt = new DateTime(2020, 8, 1, 0, 0, 0, DateTimeKind.Utc),
                VinculoLaboralId = "BUK:7312:2020-08-01",
                EarningPeriodId = "2020-2021",
                PostingKey = "Legacy:7312:2020-2021",
                SourceSystem = VacationMovementSource.Historico,
            });
            await seed.SaveChangesAsync();
        }

        _client.Earned = [Earned(8, "2026-08-01", 30m)];

        var service = CreateService();
        await service.SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var old = await db.VacationMovements.SingleAsync(row => row.PostingKey == "Legacy:7312:2020-2021");
        Assert.Equal("BUK:7312:2020-08-01", old.VinculoLaboralId);
        Assert.Equal(30m, old.Days);

        var current = await db.VacationMovements.SingleAsync(row =>
            row.EmployeeId == employeeId
            && row.VinculoLaboralId == "BUK:7312:2026-08-01"
            && row.State == VacationMovementState.Vigente);
        Assert.Equal("2026-2027", current.EarningPeriodId);
        Assert.Equal(VacationMovementType.Devengo, current.Type);
    }

    [Fact]
    public async Task SyncAsync_incorpora_un_empleado_existente_sin_Ledger()
    {
        const int employeeId = 7314;
        await SeedEmployeeAsync(employeeId, "Existente sin Ledger", new DateOnly(2025, 8, 1));
        await using (var seed = new IbrDbContext(_options))
        {
            seed.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = employeeId,
                Period = "2025-2026",
                PeriodStartDate = new DateOnly(2025, 8, 1),
                PeriodEndDate = new DateOnly(2026, 7, 31),
                BagType = VacationLedgerCategory.Legales,
                IsCurrent = true,
                CalculatedAt = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            });
            await seed.SaveChangesAsync();
        }

        _client.Earned = [Earned(8, "2026-08-01", 30m)];

        var service = CreateService();
        await service.SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var movement = await db.VacationMovements.SingleAsync(row =>
            row.EmployeeId == employeeId
            && row.VinculoLaboralId == "BUK:7314:2025-08-01"
            && row.State == VacationMovementState.Vigente);
        Assert.Equal("2026-2027", movement.EarningPeriodId);
        Assert.Equal(30m, movement.Days);
    }

    [Fact]
    public async Task SyncAsync_nuevo_sin_evidencia_no_inventa_derechos()
    {
        const int employeeId = 7315;
        await SeedEmployeeAsync(employeeId, "Ingreso sin evidencia", new DateOnly(2026, 8, 1));
        _client.Earned = [];

        var service = CreateService();
        await service.SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        Assert.False(await db.VacationMovements.AnyAsync(row => row.EmployeeId == employeeId));
        Assert.Equal(0, await db.LedgerFinales.CountAsync(row =>
            row.EmployeeId == employeeId && row.Period == "2026-2027"));
    }

    [Fact]
    public async Task SyncAsync_actualiza_truncas_V2_por_delta_sin_duplicar()
    {
        const int employeeId = 7321;
        await SeedEmployeeAsync(employeeId, "Truncas V2", new DateOnly(2026, 8, 1));
        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.Truncas,
                Period = "2026-2027",
                Date = new DateOnly(2026, 8, 1),
                Days = 10m,
                ReferenceType = VacationMovementReference.Apertura,
                State = VacationMovementState.Vigente,
                CreatedBy = "tester",
                CreatedAt = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
                VinculoLaboralId = "BUK:7321:2026-08-01",
                EarningPeriodId = "2026-2027",
                PostingKey = "Opening:7321:Truncas",
                SourceSystem = VacationMovementSource.Opening,
                SourceRecordKey = VacationOpeningComponent.Truncas,
            });
            await seed.SaveChangesAsync();
        }

        _client.Earned = [Earned(8, "2026-08-01", 12.5m, proportional: true)];

        var service = CreateService();
        var result = await service.SyncAsync(connectionId: 1);
        Assert.Equal(0, result.Failed);

        await using (var db = new IbrDbContext(_options))
        {
            var truncas = await db.VacationMovements
                .Where(row => row.EmployeeId == employeeId
                              && row.State == VacationMovementState.Vigente
                              && row.Bag == VacationMovementBag.Truncas)
                .ToListAsync();
            Assert.Equal(12.5m, truncas.Sum(row => row.Days));
            Assert.Single(truncas, row => row.SourceRecordKey!.StartsWith("BukTruncas:"));
        }

        await service.SyncAsync(connectionId: 1);
        await using var replay = new IbrDbContext(_options);
        Assert.Equal(12.5m, await replay.VacationMovements
            .Where(row => row.EmployeeId == employeeId
                          && row.State == VacationMovementState.Vigente
                          && row.Bag == VacationMovementBag.Truncas)
            .SumAsync(row => row.Days));
        Assert.Equal(1, await replay.VacationMovements.CountAsync(row =>
            row.EmployeeId == employeeId
            && row.SourceRecordKey!.StartsWith("BukTruncas:")));

        // Buk corrige la trunca a la baja: se publica el delta negativo, no un segundo derecho.
        _client.Earned = [Earned(8, "2026-08-01", 8m, proportional: true)];
        await service.SyncAsync(connectionId: 1);
        await using var corrected = new IbrDbContext(_options);
        Assert.Equal(8m, await corrected.VacationMovements
            .Where(row => row.EmployeeId == employeeId
                          && row.State == VacationMovementState.Vigente
                          && row.Bag == VacationMovementBag.Truncas)
            .SumAsync(row => row.Days));
        Assert.Equal(2, await corrected.VacationMovements.CountAsync(row =>
            row.EmployeeId == employeeId
            && row.SourceRecordKey!.StartsWith("BukTruncas:")));
    }

    [Fact]
    public async Task SyncAsync_incremental_relee_truncas_actualizadas_en_Buk_aunque_la_evidencia_local_estuviera_al_dia()
    {
        const int employeeId = 7322;
        var hireDate = new DateOnly(2020, 1, 1);
        var vinculo = $"BUK:{employeeId}:{hireDate:yyyy-MM-dd}";
        await SeedEmployeeAsync(employeeId, "Truncas incrementales actualizadas", hireDate);

        await using (var seed = new IbrDbContext(_options))
        {
            seed.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2026, 1, 1),
                EarnedDays = 0.67m,
                IsProportional = true,
                SyncedAt = new DateTime(2026, 12, 14, 20, 0, 0, DateTimeKind.Utc),
            });
            seed.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Truncas,
                Bag = VacationMovementBag.Truncas,
                Period = "2026-2027",
                Date = new DateOnly(2026, 12, 14),
                Days = 0.67m,
                ReferenceType = VacationMovementReference.Manual,
                State = VacationMovementState.Vigente,
                CreatedBy = "tester",
                CreatedAt = new DateTime(2026, 12, 14, 22, 0, 0, DateTimeKind.Utc),
                VinculoLaboralId = vinculo,
                EarningPeriodId = "2026-2027",
                PostingKey = "BukTruncas:7322:initial",
                SourceSystem = VacationMovementSource.Buk,
                SourceRecordKey = "BukTruncas:2026-2027:0.67",
            });
            await seed.SaveChangesAsync();
        }

        _client.Earned = [Earned(8, "2026-01-01", 0.75m, proportional: true)];
        var service = CreateService(new FixedClock(
            new DateTimeOffset(2026, 12, 15, 22, 0, 0, TimeSpan.Zero)));

        var result = await service.SyncAsync(connectionId: 1);
        Assert.Equal(0, result.Failed);

        await using (var db = new IbrDbContext(_options))
        {
            var evidence = await db.PeriodosApiBuk.SingleAsync(row => row.EmployeeId == employeeId);
            Assert.Equal(0.75m, evidence.EarnedDays);

            var truncaMovements = await db.VacationMovements
                .Where(row => row.EmployeeId == employeeId
                              && row.Period == "2026-2027"
                              && row.Bag == VacationMovementBag.Truncas
                              && row.State == VacationMovementState.Vigente)
                .ToListAsync();
            Assert.Equal(0.75m, truncaMovements.Sum(row => row.Days));
            Assert.Single(truncaMovements, row => row.Days == 0.08m);

            var ledger = await db.LedgerFinales.SingleAsync(row =>
                row.EmployeeId == employeeId
                && row.Period == "2026-2027"
                && row.BagType == VacationLedgerCategory.Legales
                && row.IsCurrent);
            Assert.Equal(0.75m, ledger.TruncatedDays);
        }

        await service.SyncAsync(connectionId: 1);
        Assert.Equal(0.75m, await ReadAsync(db => db.VacationMovements
            .Where(row => row.EmployeeId == employeeId
                          && row.Period == "2026-2027"
                          && row.Bag == VacationMovementBag.Truncas
                          && row.State == VacationMovementState.Vigente)
            .SumAsync(row => row.Days)));
        Assert.Equal(1, await ReadAsync(db => db.VacationMovements.CountAsync(row =>
            row.EmployeeId == employeeId
            && row.SourceRecordKey!.StartsWith("BukTruncas:")
            && row.Days == 0.08m)));
    }

    [Fact]
    public async Task SyncAsync_integra_publicacion_de_solicitudes_Buk_al_Ledger_V2()
    {
        const int employeeId = 7331;
        const int requestId = 9331;
        await SeedEmployeeAsync(employeeId, "Posting Buk V2", new DateOnly(2026, 8, 1));
        _client.Earned = [Earned(8, "2026-08-01", 30m)];
        _client.Requests.Add(BukRequest(
            requestId, employeeId, "2026-11-02", "2026-11-06", "approved", requestedAt: "2026-10-15"));

        var clock = new FixedClock(new DateTimeOffset(2026, 11, 19, 17, 0, 0, TimeSpan.Zero));
        var factory = new TestDbContextFactory(_options);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Vacations:PriorizarLegales"] = "true",
            })
            .Build();
        var posting = new BukVacationLedgerPostingService(
            factory,
            new VacationFifoProposalService(factory, configuration, clock),
            new VacationMovementService(factory, new AllowAllWriteGuard(), clock),
            clock,
            Options.Create(new VacationBukLedgerOptions
            {
                Enabled = true,
                DryRun = false,
                MaxRequests = 50,
            }));

        var service = CreateService(
            clock,
            bukLedger: new VacationBukLedgerOptions { Enabled = true, DryRun = false, MaxRequests = 50 },
            bukPosting: posting);

        await service.SyncAsync(connectionId: 1);

        await using (var beforeRepair = new IbrDbContext(_options))
        {
            var assignment = await beforeRepair.VacationRequestAssignments.AsNoTracking()
                .SingleAsync(row => row.VacationId == requestId);
            var movementService = new VacationMovementService(
                factory, new AllowAllWriteGuard(), clock);
            await movementService.ReasignarGoceAsync(requestId, new VacationReassignmentInput(
                "Reatribución FIFORepair de prueba", "tester", new DateOnly(2026, 11, 19),
                [new VacationReassignmentAllocationInput(assignment.Bag, assignment.Period, assignment.Days)],
                $"FIFORepair:20261216:{requestId}", "IBR", $"FIFORepair:20261216:{requestId}"));
        }

        await service.SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var goce = await db.VacationMovements.SingleAsync(row =>
            row.EmployeeId == employeeId
            && row.Type == VacationMovementType.Goce
            && row.ReferenceId == requestId
            && row.ReversalOfMovementId == null
            && row.State == VacationMovementState.Vigente);
        Assert.Equal(-5m, goce.Days);
        Assert.Equal("BUK:7331:2026-08-01", goce.VinculoLaboralId);
        Assert.StartsWith("FIFORepair:20261216:", goce.PostingKey);
        var finalAssignment = await db.VacationRequestAssignments.SingleAsync(row =>
            row.VacationId == requestId && row.MovementId == goce.Id);
        Assert.Equal(5m, finalAssignment.Days);
    }

    [Fact]
    public async Task SyncAsync_no_incorpora_ingresos_futuros_al_Ledger_V2()
    {
        const int employeeId = 7313;
        await SeedEmployeeAsync(employeeId, "Ingreso Futuro Ledger V2", new DateOnly(2026, 12, 17));
        _client.Earned =
        [
            Earned(8, "2026-12-17", 30m),
            Earned(8, "2026-12-17", 2.5m, proportional: true),
        ];

        var service = CreateService();
        await service.SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        Assert.False(await db.VacationMovements.AnyAsync(row => row.EmployeeId == employeeId));
        Assert.False(await db.LedgerFinales.AnyAsync(row => row.EmployeeId == employeeId));
    }

    [Fact]
    public async Task SyncAsync_cierra_el_aniversario_con_V2_y_genera_el_siguiente_periodo()
    {
        const int employeeId = 7301;
        var hireDate = new DateOnly(2025, 8, 1);
        await SeedV2OpeningAsync(employeeId, hireDate, blocked: false);

        var service = CreateService();
        await service.SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var closure = await db.VacationClosures.SingleAsync(row => row.EmployeeId == employeeId);
        Assert.Equal(30m, closure.EarnedDays);
        Assert.Equal(30m, closure.RecognizedRights);
        Assert.Equal(4m, closure.TakenDays);
        Assert.Equal(26m, closure.ClosingBalance);

        var closingMovements = await db.VacationMovements
            .Where(row => row.EmployeeId == employeeId
                          && row.ReferenceType == VacationMovementReference.Cierre)
            .ToListAsync();
        Assert.Equal(2, closingMovements.Count);
        Assert.All(closingMovements, row => Assert.Equal(VacationMovementType.Traspaso, row.Type));

        var openingTruncas = await db.VacationMovements.SingleAsync(row =>
            row.EmployeeId == employeeId
            && row.SourceRecordKey == VacationOpeningComponent.Truncas);
        Assert.Equal(VacationMovementType.Ajuste, openingTruncas.Type);
        Assert.Equal(VacationMovementBag.Truncas, openingTruncas.Bag);
        Assert.Equal(10m, openingTruncas.Days);

        var nextLegales = await db.LedgerFinales.SingleAsync(row =>
            row.EmployeeId == employeeId
            && row.Period == "2026-2027"
            && row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(2.5m, nextLegales.TruncatedDays);
        Assert.Equal(new DateOnly(2026, 8, 1), nextLegales.PeriodStartDate);
        Assert.Single(await db.LedgerFinales
            .Where(row => row.EmployeeId == employeeId
                          && row.Period == "2026-2027"
                          && row.BagType == VacationLedgerCategory.LegalesVencidas)
            .ToListAsync());

        Assert.False(await db.VacationMovements.AnyAsync(row =>
            row.EmployeeId == employeeId
            && row.Type == VacationMovementType.Devengo
            && row.Reason == "Cierre por aniversario"));

        // Repetir la sincronización no duplica cierre ni asientos.
        await service.SyncAsync(connectionId: 1);
        await using var replay = new IbrDbContext(_options);
        Assert.Equal(1, await replay.VacationClosures.CountAsync(row => row.EmployeeId == employeeId));
        Assert.Equal(2, await replay.VacationMovements.CountAsync(row =>
            row.EmployeeId == employeeId
            && row.ReferenceType == VacationMovementReference.Cierre));
    }

    [Fact]
    public async Task SyncAsync_acepta_fecha_de_consolidacion_Buk_un_dia_despues_del_aniversario()
    {
        const int employeeId = 7309;
        var hireDate = new DateOnly(2025, 8, 1);
        await SeedV2OpeningAsync(employeeId, hireDate, blocked: false);
        _client.Earned = [Earned(8, "2025-08-02", 29.5833m)];

        await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var closure = await db.VacationClosures.SingleAsync(row => row.EmployeeId == employeeId);
        Assert.Equal(29.5833m, closure.EarnedDays);
        Assert.Equal(25.5833m, closure.ClosingBalance);
    }

    [Fact]
    public async Task SyncAsync_no_cierra_automaticamente_una_apertura_de_baja_confianza()
    {
        const int employeeId = 7302;
        await SeedV2OpeningAsync(employeeId, new DateOnly(2025, 8, 1), blocked: true);

        var service = CreateService();
        await service.SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        Assert.False(await db.VacationClosures.AnyAsync(row => row.EmployeeId == employeeId));
        Assert.False(await db.VacationMovements.AnyAsync(row =>
            row.EmployeeId == employeeId
            && row.ReferenceType == VacationMovementReference.Cierre));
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

        var legales = await db.LedgerFinales.SingleAsync(row =>
            row.EmployeeId == 6887
            && row.Period == "2026-2027"
            && row.BagType == VacationLedgerCategory.Legales
            && row.IsCurrent);
        Assert.Equal(26.5m, legales.TruncatedDays);
        Assert.Equal(26.5m, legales.PendingBalance);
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

        // Si una corrida previa persistió la solicitud y falló antes de crear el plan espejo,
        // la siguiente corrida debe reconciliarla aunque Buk no reporte cambios en la solicitud.
        await using (var cleanup = new IbrDbContext(_options))
        {
            cleanup.VacationPlans.RemoveRange(await cleanup.VacationPlans
                .Where(candidate => candidate.EmployeeId == 6887).ToListAsync());
            await cleanup.SaveChangesAsync();
        }

        await CreateService().SyncAsync(connectionId: 1);

        await using var recovered = new IbrDbContext(_options);
        var recoveredPlan = Assert.Single(await recovered.VacationPlans
            .Where(candidate => candidate.EmployeeId == 6887).ToListAsync());
        Assert.Equal(5001, recoveredPlan.SolicitudId);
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
        Assert.Empty(rows);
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

    [Fact]
    public async Task SyncAsync_promotes_submitted_request_to_approved_and_clears_audit()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Angel Alfredo Peñalver Elias");

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationRequests.Add(Request(35340, employeeId, "2026-11-23", "2026-11-29", 7m, "submitted", audit: true));
            await seed.SaveChangesAsync();
        }

        _client.Requests.Add(new BukVacationRequest
        {
            Id = 35340,
            EmployeeId = employeeId,
            StartDate = "2026-11-23",
            EndDate = "2026-11-29",
            CalendarDays = 7m,
            WorkingDays = 7m,
            Status = "approved",
            VacationTypeId = 4,
            ApprovedAt = new DateTime(2026, 11, 28, 23, 10, 4, DateTimeKind.Local),
        });

        var service = CreateService(new FixedClock(new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero)));
        var result = await service.SyncAsync(connectionId: 1);

        Assert.Equal(1, result.Requests);

        await using (var db = new IbrDbContext(_options))
        {
            var request = await db.VacationRequests.SingleAsync(candidate => candidate.VacationId == 35340);
            Assert.Equal("approved", request.Status);
            Assert.NotNull(request.ApprovedAt);
            Assert.False(request.RequiereAuditoria);
            Assert.Null(request.FechaDeteccionAnulacion);
        }

        // Segunda corrida: mismo feed, cero cambios.
        var again = await service.SyncAsync(connectionId: 1);
        Assert.Equal(0, again.Requests);
    }

    [Fact]
    public async Task SyncAsync_promotes_pre_approved_request_to_approved_and_clears_audit()
    {
        const int employeeId = 6761;
        await SeedEmployeeAsync(employeeId, "Jenni Chuctaya Vasquez");

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationRequests.Add(Request(35109, employeeId, "2026-11-18", "2026-11-18", 1m, "pre_approved", audit: true));
            await seed.SaveChangesAsync();
        }

        _client.Requests.Add(new BukVacationRequest
        {
            Id = 35109,
            EmployeeId = employeeId,
            StartDate = "2026-11-18",
            EndDate = "2026-11-18",
            CalendarDays = 1m,
            WorkingDays = 1m,
            Status = "approved",
            VacationTypeId = 4,
            ApprovedAt = new DateTime(2026, 11, 23, 18, 32, 37, DateTimeKind.Local),
        });

        var service = CreateService(new FixedClock(new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero)));
        await service.SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var request = await db.VacationRequests.SingleAsync(candidate => candidate.VacationId == 35109);
        Assert.Equal("approved", request.Status);
        Assert.NotNull(request.ApprovedAt);
        Assert.False(request.RequiereAuditoria);
        Assert.Null(request.FechaDeteccionAnulacion);
    }

    [Fact]
    public async Task SyncAsync_contabiliza_transicion_preaprobada_y_reserva_aprobacion_futura_idempotentemente()
    {
        const int employeeId = 7332;
        const int enjoyedRequestId = 35110;
        const int futureRequestId = 35111;
        var hireDate = new DateOnly(2026, 8, 1);
        await SeedEmployeeAsync(employeeId, "Transicion preaprobada Ledger", hireDate);
        _client.Earned = [Earned(8, "2026-08-01", 30m)];

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationRequests.Add(Request(
                enjoyedRequestId, employeeId, "2026-11-18", "2026-11-18", 1m,
                "pre_approved", audit: true));
            await seed.SaveChangesAsync();
        }

        _client.Requests =
        [
            BukRequest(enjoyedRequestId, employeeId, "2026-11-18", "2026-11-18", "approved",
                requestedAt: "2026-11-10"),
            BukRequest(futureRequestId, employeeId, "2026-12-17", "2026-12-17", "approved",
                requestedAt: "2026-12-07"),
        ];

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero));
        var factory = new TestDbContextFactory(_options);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Vacations:PriorizarLegales"] = "true",
            })
            .Build();
        var posting = new BukVacationLedgerPostingService(
            factory,
            new VacationFifoProposalService(factory, configuration, clock),
            new VacationMovementService(factory, new AllowAllWriteGuard(), clock),
            clock,
            Options.Create(new VacationBukLedgerOptions
            {
                Enabled = true,
                DryRun = false,
                MaxRequests = 50,
            }));
        var service = CreateService(
            clock,
            bukLedger: new VacationBukLedgerOptions { Enabled = true, DryRun = false, MaxRequests = 50 },
            bukPosting: posting);

        await service.SyncAsync(connectionId: 1);

        await using (var db = new IbrDbContext(_options))
        {
            var promoted = await db.VacationRequests.SingleAsync(row => row.VacationId == enjoyedRequestId);
            Assert.Equal("approved", promoted.Status);
            Assert.False(promoted.RequiereAuditoria);

            var goce = await db.VacationMovements.SingleAsync(row =>
                row.EmployeeId == employeeId
                && row.Type == VacationMovementType.Goce
                && row.ReferenceId == enjoyedRequestId
                && row.State == VacationMovementState.Vigente);
            Assert.Equal(-1m, goce.Days);
            Assert.Equal(1, await db.VacationRequestAssignments.CountAsync(row =>
                row.VacationId == enjoyedRequestId && row.MovementId == goce.Id));

            var ledger = await db.LedgerFinales.SingleAsync(row =>
                row.EmployeeId == employeeId
                && row.Period == "2026-2027"
                && row.BagType == VacationLedgerCategory.Legales
                && row.IsCurrent);
            Assert.Equal(1m, ledger.TakenDays);
            Assert.Equal(1m, ledger.ReservasAprobadas);
        }

        var movementCount = await ReadAsync(db => db.VacationMovements.CountAsync(row =>
            row.EmployeeId == employeeId && row.Type == VacationMovementType.Goce));
        var assignmentCount = await ReadAsync(db => db.VacationRequestAssignments.CountAsync(row =>
            row.VacationId == enjoyedRequestId));

        await service.SyncAsync(connectionId: 1);

        Assert.Equal(movementCount, await ReadAsync(db => db.VacationMovements.CountAsync(row =>
            row.EmployeeId == employeeId && row.Type == VacationMovementType.Goce)));
        Assert.Equal(assignmentCount, await ReadAsync(db => db.VacationRequestAssignments.CountAsync(row =>
            row.VacationId == enjoyedRequestId)));
    }

    [Fact]
    public async Task SyncAsync_does_not_audit_when_page_omits_request_but_individual_get_finds_it()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Angel Alfredo Peñalver Elias");

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationRequests.Add(Request(35340, employeeId, "2026-11-23", "2026-11-29", 7m, "submitted", audit: false));
            await seed.SaveChangesAsync();
        }

        // El feed paginado trae otra solicitud; la 35340 solo aparece en la consulta individual.
        _client.Requests.Add(new BukVacationRequest
        {
            Id = 9001,
            EmployeeId = employeeId,
            StartDate = "2027-01-11",
            EndDate = "2027-01-15",
            CalendarDays = 5m,
            WorkingDays = 5m,
            Status = "submitted",
        });
        _client.IndividualRequests[35340] = new BukVacationRequest
        {
            Id = 35340,
            EmployeeId = employeeId,
            StartDate = "2026-11-23",
            EndDate = "2026-11-29",
            CalendarDays = 7m,
            WorkingDays = 7m,
            Status = "approved",
            VacationTypeId = 4,
            ApprovedAt = new DateTime(2026, 11, 28, 23, 10, 4, DateTimeKind.Local),
        };

        await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var request = await db.VacationRequests.SingleAsync(candidate => candidate.VacationId == 35340);
        Assert.Equal("approved", request.Status);
        Assert.False(request.RequiereAuditoria);
        Assert.Null(request.FechaDeteccionAnulacion);
    }

    [Fact]
    public async Task SyncAsync_does_not_audit_on_transient_individual_lookup_failure()
    {
        const int employeeId = 6761;
        await SeedEmployeeAsync(employeeId, "Jenni Chuctaya Vasquez");

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationRequests.Add(Request(35109, employeeId, "2026-11-18", "2026-11-18", 1m, "pre_approved", audit: false));
            await seed.SaveChangesAsync();
        }

        _client.Requests.Add(new BukVacationRequest
        {
            Id = 9002,
            EmployeeId = employeeId,
            StartDate = "2027-02-01",
            EndDate = "2027-02-01",
            CalendarDays = 1m,
            WorkingDays = 1m,
            Status = "submitted",
        });
        _client.IndividualFailure = vacationId =>
            vacationId == 35109 ? new HttpRequestException("timeout simulado") : null;

        await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var request = await db.VacationRequests.SingleAsync(candidate => candidate.VacationId == 35109);
        Assert.Equal("pre_approved", request.Status);
        Assert.NotEqual(true, request.RequiereAuditoria);
        Assert.Null(request.FechaDeteccionAnulacion);
    }

    [Fact]
    public async Task SyncAsync_uses_requested_at_window_and_preserves_future_or_tracked_requests()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Angel Alfredo Peñalver Elias");

        // Hoy 2026-12-02 con lookback de 3 meses => RequestedAt mínimo 2026-09-02.
        _client.Requests.AddRange(
        [
            BukRequest(1, employeeId, "2026-08-10", "2026-08-10", "submitted", requestedAt: "2026-08-01"), // vieja + goce pasado
            BukRequest(2, employeeId, "2026-09-02", "2026-09-02", "submitted", requestedAt: "2026-09-02"), // borde de ventana
            BukRequest(3, employeeId, "2027-12-31", "2027-12-31", "submitted", requestedAt: "2026-08-01"), // vieja + goce futuro
            BukRequest(4, employeeId, "2026-01-01", "2026-01-01", "submitted", requestedAt: "2026-08-01"), // vieja + goce pasado
            BukRequest(5, employeeId, "2028-06-01", "2028-06-05", "submitted", requestedAt: "2026-11-01"), // futura lejana
            BukRequest(11, employeeId, "2026-01-10", "2026-01-10", "approved", requestedAt: "2026-01-01"), // local pendiente en auditoría
            BukRequest(12, employeeId, "2026-01-01", "2026-01-01", "approved", requestedAt: "2026-01-01"), // local cerrada
        ]);

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationRequests.Add(Request(11, employeeId, "2026-01-10", "2026-01-10", 1m, "submitted", audit: true));
            seed.VacationRequests.Add(Request(12, employeeId, "2026-01-01", "2026-01-01", 1m, "rejected", audit: false));
            await seed.SaveChangesAsync();
        }

        var service = CreateService(new FixedClock(new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero)));
        await service.SyncAsync(connectionId: 1);

        // No se usan filtros de fecha de goce: end_after podría excluir una solicitud reciente
        // con goce antiguo y start_before recortaría el goce futuro.
        Assert.All(_client.Filters, filter => Assert.Null(filter?.EndAfter));
        Assert.All(_client.Filters, filter => Assert.Null(filter?.StartBefore));
        Assert.All(_client.Filters, filter => Assert.Null(filter?.Date));
        Assert.All(_client.Filters, filter => Assert.Null(filter?.EndDate));

        // El respaldo de aprobadas se consulta siempre para no dejar transiciones sin recuperar.
        Assert.Contains(_client.Filters, filter => filter?.Status == "approved");

        await using var db = new IbrDbContext(_options);
        var ids = await db.VacationRequests
            .Where(request => request.EmployeeId == employeeId)
            .Select(request => request.VacationId)
            .ToListAsync();

        Assert.DoesNotContain(1, ids);
        Assert.Contains(2, ids);
        Assert.Contains(3, ids);
        Assert.DoesNotContain(4, ids);
        Assert.Contains(5, ids);

        // La pendiente antigua se refresca aunque haya quedado fuera de la ventana.
        var outsidePending = await db.VacationRequests.SingleAsync(request => request.VacationId == 11);
        Assert.Equal("approved", outsidePending.Status);
        Assert.False(outsidePending.RequiereAuditoria);

        // La cerrada histórica no se toca.
        var outsideClosed = await db.VacationRequests.SingleAsync(request => request.VacationId == 12);
        Assert.Equal("rejected", outsideClosed.Status);
    }

    [Fact]
    public async Task SyncAsync_honors_configured_request_lookback()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Angel Alfredo Peñalver Elias");

        // Hoy 2026-12-02 con lookback de 1 mes => RequestedAt mínimo 2026-11-02.
        _client.Requests.AddRange(
        [
            BukRequest(21, employeeId, "2026-11-15", "2026-11-15", "submitted", requestedAt: "2026-11-01"),
            BukRequest(22, employeeId, "2026-11-20", "2026-11-20", "submitted", requestedAt: "2026-11-02"),
            BukRequest(23, employeeId, "2027-03-01", "2027-03-01", "submitted", requestedAt: "2025-01-01"),
        ]);

        await CreateService(
                new FixedClock(new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero)),
                options => options.VacationRequestLookbackMonths = 1)
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var ids = await db.VacationRequests
            .Where(request => request.EmployeeId == employeeId)
            .Select(request => request.VacationId)
            .ToListAsync();

        Assert.DoesNotContain(21, ids);
        Assert.Contains(22, ids);
        Assert.Contains(23, ids);
    }

    [Fact]
    public async Task SyncAsync_applies_rejection_and_cancellation_transitions()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Angel Alfredo Peñalver Elias");

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationRequests.Add(Request(30, employeeId, "2026-12-10", "2026-12-12", 3m, "submitted", audit: false));
            seed.VacationRequests.Add(Request(31, employeeId, "2026-12-15", "2026-12-16", 2m, "submitted", audit: false));
            seed.VacationRequests.Add(Request(32, employeeId, "2026-12-20", "2026-12-21", 2m, "approved", audit: false,
                requestedAt: "2026-11-25", approvedAt: "2026-11-26"));
            await seed.SaveChangesAsync();
        }

        _client.Requests.AddRange(
        [
            BukRequest(30, employeeId, "2026-12-10", "2026-12-12", "rejected", requestedAt: "2026-11-20"),
            BukRequest(31, employeeId, "2026-12-15", "2026-12-16", "cancelled", requestedAt: "2026-11-20"),
            BukRequest(32, employeeId, "2026-12-20", "2026-12-21", "cancelled", requestedAt: "2026-11-25"),
        ]);

        await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var rejected = await db.VacationRequests.SingleAsync(request => request.VacationId == 30);
        var cancelled = await db.VacationRequests.SingleAsync(request => request.VacationId == 31);
        var approvedToCancelled = await db.VacationRequests.SingleAsync(request => request.VacationId == 32);

        Assert.Equal("rejected", rejected.Status);
        Assert.Equal("cancelled", cancelled.Status);
        Assert.Equal("cancelled", approvedToCancelled.Status);
        Assert.Null(approvedToCancelled.ApprovedAt);
        Assert.False(approvedToCancelled.RequiereAuditoria);
    }

    [Fact]
    public async Task SyncAsync_imports_approved_request_even_when_main_feed_omits_it()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Angel Alfredo Peñalver Elias");

        // El feed principal (sin status) no trae la aprobada; solo aparece al pedir status=approved.
        _client.Requests.Add(BukRequest(9003, employeeId, "2027-01-05", "2027-01-05", "submitted",
            requestedAt: "2026-11-20"));
        _client.ApprovedFeed.Add(new BukVacationRequest
        {
            Id = 35340,
            EmployeeId = employeeId,
            StartDate = "2026-11-23",
            EndDate = "2026-11-29",
            CalendarDays = 7m,
            WorkingDays = 7m,
            Status = "approved",
            VacationTypeId = 4,
            RequestedAt = new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Local),
            ApprovedAt = new DateTime(2026, 11, 28, 23, 10, 4, DateTimeKind.Local),
        });

        await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var approved = await db.VacationRequests.SingleAsync(request => request.VacationId == 35340);
        Assert.Equal("approved", approved.Status);
        Assert.NotNull(approved.ApprovedAt);
        Assert.False(approved.RequiereAuditoria);
    }

    [Fact]
    public async Task SyncAsync_updates_balances_and_sets_independent_timestamp()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Angel Alfredo Peñalver Elias");
        var lastSync = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);

        await using (var seed = new IbrDbContext(_options))
        {
            var seededEmployee = await seed.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
            seededEmployee.SaldoActualBuk = 63.00m;
            seededEmployee.SaldoLegalesBuk = 63.00m;
            seededEmployee.SaldoLegalesVencidasBuk = 0m;
            seededEmployee.LastSyncAt = lastSync;
            await seed.SaveChangesAsync();
        }

        _client.Available[employeeId] = Available(employeeId, ("legales", 56.00m), ("legales_vencidas", 0m));

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero)); // 03:00 Lima
        var result = await CreateService(clock).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var updated = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Equal(56.00m, updated.SaldoActualBuk);
        Assert.Equal(56.00m, updated.SaldoLegalesBuk);
        Assert.Equal(0m, updated.SaldoLegalesVencidasBuk);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, updated.SaldosBukSyncAt);
        Assert.Equal(lastSync, updated.LastSyncAt);
        Assert.Equal(1, result.BalancesProcessed);
        Assert.Equal(1, result.BalancesUpdated);
        Assert.Equal(0, result.BalancesSkipped);
    }

    [Fact]
    public async Task SyncAsync_preserves_negative_balances_from_buk()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Angel Alfredo Peñalver Elias");
        _client.Available[employeeId] = Available(employeeId, ("legales", -3.50m), ("legales_vencidas", 2.00m));

        await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Equal(-1.50m, employee.SaldoActualBuk);
        Assert.Equal(-3.50m, employee.SaldoLegalesBuk);
        Assert.Equal(2.00m, employee.SaldoLegalesVencidasBuk);
    }

    [Fact]
    public async Task SyncAsync_zeroes_balances_when_available_array_is_empty()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Angel Alfredo Peñalver Elias");

        await using (var seed = new IbrDbContext(_options))
        {
            var seededEmployee = await seed.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
            seededEmployee.SaldoActualBuk = 10.00m;
            seededEmployee.SaldoLegalesBuk = 10.00m;
            seededEmployee.SaldoLegalesVencidasBuk = 0m;
            await seed.SaveChangesAsync();
        }

        _client.Available[employeeId] = new BukVacationsAvailable { EmployeeId = employeeId, Vacations = [] };

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero));
        var result = await CreateService(clock).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Equal(0m, employee.SaldoActualBuk);
        Assert.Equal(0m, employee.SaldoLegalesBuk);
        Assert.Equal(0m, employee.SaldoLegalesVencidasBuk);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, employee.SaldosBukSyncAt);
        Assert.Equal(1, result.BalancesProcessed);
        Assert.Equal(1, result.BalancesUpdated);
        Assert.Equal(0, result.BalancesFailed);
        Assert.Null(result.BalancesFailedIds);
    }

    [Fact]
    public async Task SyncAsync_preserves_previous_balance_when_vacations_property_is_null()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Empleado Prueba");
        var previousSync = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);

        await using (var seed = new IbrDbContext(_options))
        {
            var seededEmployee = await seed.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
            seededEmployee.SaldoActualBuk = 10.00m;
            seededEmployee.SaldoLegalesBuk = 10.00m;
            seededEmployee.SaldoLegalesVencidasBuk = 1.00m;
            seededEmployee.SaldosBukSyncAt = previousSync;
            await seed.SaveChangesAsync();
        }

        _client.Available[employeeId] = new BukVacationsAvailable { EmployeeId = employeeId, Vacations = null };

        var result = await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Equal(10.00m, employee.SaldoActualBuk);
        Assert.Equal(10.00m, employee.SaldoLegalesBuk);
        Assert.Equal(1.00m, employee.SaldoLegalesVencidasBuk);
        Assert.Equal(previousSync, employee.SaldosBukSyncAt);
        Assert.Equal(1, result.BalancesProcessed);
        Assert.Equal(0, result.BalancesUpdated);
        Assert.Equal(1, result.BalancesFailed);
        Assert.Equal(employeeId.ToString(), result.BalancesFailedIds);
    }

    [Fact]
    public async Task SyncAsync_rejects_balance_when_employee_id_does_not_match()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Empleado Prueba");

        _client.Available[employeeId] = new BukVacationsAvailable
        {
            EmployeeId = employeeId + 1,
            Vacations = [new BukVacationStock { Name = "legales", Stock = 5.00m }],
        };

        var result = await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        Assert.Equal(0, result.BalancesUpdated);
        Assert.Equal(1, result.BalancesFailed);
        Assert.Equal(employeeId.ToString(), result.BalancesFailedIds);
    }

    [Fact]
    public async Task SyncAsync_rejects_balance_when_employee_id_is_missing()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Empleado Prueba");

        _client.Available[employeeId] = new BukVacationsAvailable
        {
            EmployeeId = null,
            Vacations = [new BukVacationStock { Name = "legales", Stock = 5.00m }],
        };

        var result = await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        Assert.Equal(0, result.BalancesUpdated);
        Assert.Equal(1, result.BalancesFailed);
        Assert.Equal(employeeId.ToString(), result.BalancesFailedIds);
    }

    [Fact]
    public async Task SyncAsync_rejects_balance_with_malformed_bag()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Empleado Prueba");

        _client.Available[employeeId] = new BukVacationsAvailable
        {
            EmployeeId = employeeId,
            Vacations = [new BukVacationStock { Name = null, Stock = 1.00m }],
        };

        var result = await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        Assert.Equal(0, result.BalancesUpdated);
        Assert.Equal(1, result.BalancesFailed);
        Assert.Equal(employeeId.ToString(), result.BalancesFailedIds);
    }

    [Fact]
    public async Task SyncAsync_maps_unknown_bag_into_total_without_zeroing()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Empleado Prueba");

        _client.Available[employeeId] = new BukVacationsAvailable
        {
            EmployeeId = employeeId,
            Vacations = [new BukVacationStock { Name = "bolsa_nueva", Stock = 4.50m }],
        };

        var result = await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Equal(4.50m, employee.SaldoActualBuk);
        Assert.Equal(0m, employee.SaldoLegalesBuk);
        Assert.Equal(0m, employee.SaldoLegalesVencidasBuk);
        Assert.Equal(1, result.BalancesUpdated);
        Assert.Equal(0, result.BalancesFailed);
    }

    [Fact]
    public async Task SyncAsync_preserves_previous_balance_on_technical_error()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Empleado Prueba");
        var previousSync = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);

        await using (var seed = new IbrDbContext(_options))
        {
            var seededEmployee = await seed.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
            seededEmployee.SaldoActualBuk = 10.00m;
            seededEmployee.SaldoLegalesBuk = 10.00m;
            seededEmployee.SaldoLegalesVencidasBuk = 1.00m;
            seededEmployee.SaldosBukSyncAt = previousSync;
            await seed.SaveChangesAsync();
        }

        _client.AvailableFailures.Add(employeeId);

        var result = await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Equal(10.00m, employee.SaldoActualBuk);
        Assert.Equal(10.00m, employee.SaldoLegalesBuk);
        Assert.Equal(1.00m, employee.SaldoLegalesVencidasBuk);
        Assert.Equal(previousSync, employee.SaldosBukSyncAt);
        Assert.Equal(1, result.BalancesFailed);
        Assert.Equal(employeeId.ToString(), result.BalancesFailedIds);
    }

    [Fact]
    public async Task SyncAsync_full_first_pass_then_incremental_cycles_do_not_sync_balances()
    {
        const int firstId = 7147;
        const int secondId = 6761;
        await SeedEmployeeAsync(firstId, "Angel Alfredo Peñalver Elias");

        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = secondId,
                CompanyId = 2,
                FullName = "Jenni Chuctaya Vasquez",
                Email = $"{secondId}@example.test",
                Status = "activo",
                LastSyncAt = DateTime.UtcNow,
            });
            await seed.SaveChangesAsync();
        }

        _client.Active.Add(new BukEmployee { Id = secondId, FullName = "Jenni Chuctaya Vasquez" });
        _client.Available[firstId] = Available(firstId, ("legales", 10.00m));
        _client.Available[secondId] = Available(secondId, ("legales", 20.00m));

        var morning = new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero)); // 03:00 Lima
        var first = await CreateService(morning).SyncAsync(connectionId: 1);

        Assert.Equal(2, first.BalancesProcessed);
        Assert.Equal(2, first.BalancesUpdated);
        Assert.Equal(0, first.BalancesSkipped);
        var callsAfterFirst = _client.AvailableCalls.Count;

        var noon = new FixedClock(new DateTimeOffset(2026, 12, 3, 17, 0, 0, TimeSpan.Zero));
        var second = await CreateService(noon).SyncAsync(connectionId: 1);

        Assert.Equal(0, second.BalancesProcessed);
        Assert.Equal(0, second.BalancesSkipped);
        Assert.Equal(callsAfterFirst, _client.AvailableCalls.Count);

        // Un cambio de solicitud en el ciclo incremental no dispara vacations_available.
        _client.Requests.Add(BukRequest(7001, firstId, "2027-01-10", "2027-01-12", "submitted",
            requestedAt: "2026-12-02"));
        var third = await CreateService(noon).SyncAsync(connectionId: 1);

        Assert.Equal(0, third.BalancesProcessed);
        Assert.Equal(callsAfterFirst, _client.AvailableCalls.Count);
    }

    [Fact]
    public async Task SyncEmployeeAsync_keeps_individual_balance_update()
    {
        const int employeeId = 7147;
        await SeedEmployeeAsync(employeeId, "Angel Alfredo Peñalver Elias");
        _client.Available[employeeId] = Available(employeeId, ("legales", 56.00m));

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero));
        var result = await CreateService(clock).SyncEmployeeAsync(connectionId: 1, employeeId);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Equal(56.00m, employee.SaldoActualBuk);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, employee.SaldosBukSyncAt);
        Assert.Equal(1, result.BalancesProcessed);
        Assert.Equal(1, result.BalancesUpdated);
    }

    [Fact]
    public async Task SyncAsync_morning_full_pass_runs_even_after_manual_scan()
    {
        const int manualId = 7147;
        const int otherId = 6761;
        await SeedEmployeeAsync(manualId, "Angel Alfredo Peñalver Elias");
        await AddActiveEmployeeAsync(otherId, "Jenni Chuctaya Vasquez");
        _client.Available[manualId] = Available(manualId, ("legales", 10.00m));
        _client.Available[otherId] = Available(otherId, ("legales", 20.00m));

        // Escaneo manual a las 02:00 Lima del mismo día.
        var early = new FixedClock(new DateTimeOffset(2026, 12, 3, 7, 0, 0, TimeSpan.Zero));
        await CreateService(early).SyncEmployeeAsync(connectionId: 1, manualId);

        // El cron de las 03:00 debe seguir haciendo la pasada completa.
        var morning = new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero));
        var result = await CreateService(morning).SyncAsync(connectionId: 1);

        Assert.Equal(2, result.BalancesProcessed);
        Assert.Equal(2, result.BalancesUpdated);
        Assert.Equal(0, result.BalancesSkipped);
        Assert.Equal(2, _client.AvailableCalls.Count(id => id == manualId));
    }

    [Fact]
    public async Task SyncAsync_balance_failure_is_not_retried_on_incremental_cycles()
    {
        const int firstId = 7147;
        const int failingId = 6761;
        await SeedEmployeeAsync(firstId, "Angel Alfredo Peñalver Elias");
        await AddActiveEmployeeAsync(failingId, "Jenni Chuctaya Vasquez");
        _client.Available[firstId] = Available(firstId, ("legales", 10.00m));
        _client.Available[failingId] = Available(failingId, ("legales", 20.00m));
        _client.AvailableFailures.Add(failingId);

        var morning = new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero));
        var first = await CreateService(morning).SyncAsync(connectionId: 1);
        Assert.Equal(2, first.BalancesProcessed);
        Assert.Equal(1, first.BalancesUpdated);
        Assert.Equal(1, first.BalancesFailed);

        await using (var db = new IbrDbContext(_options))
        {
            Assert.NotNull((await db.Employees.SingleAsync(candidate => candidate.EmployeeId == firstId)).SaldosBukSyncAt);
            Assert.Null((await db.Employees.SingleAsync(candidate => candidate.EmployeeId == failingId)).SaldosBukSyncAt);
        }

        // Los ciclos de 12:00 y 17:00 no vuelven a consultar vacations_available.
        _client.AvailableFailures.Remove(failingId);
        var callsAfterMorning = _client.AvailableCalls.Count;
        var noon = new FixedClock(new DateTimeOffset(2026, 12, 3, 17, 0, 0, TimeSpan.Zero));
        var second = await CreateService(noon).SyncAsync(connectionId: 1);
        Assert.Equal(0, second.BalancesProcessed);
        Assert.Equal(0, second.BalancesUpdated);
        Assert.Equal(0, second.BalancesFailed);

        var evening = new FixedClock(new DateTimeOffset(2026, 12, 3, 22, 0, 0, TimeSpan.Zero));
        var third = await CreateService(evening).SyncAsync(connectionId: 1);
        Assert.Equal(0, third.BalancesProcessed);
        Assert.Equal(callsAfterMorning, _client.AvailableCalls.Count);
    }

    [Fact]
    public async Task SyncAsync_incremental_cycle_does_not_sync_balances_after_restart()
    {
        const int firstId = 7147;
        const int secondId = 6761;
        await SeedEmployeeAsync(firstId, "Angel Alfredo Peñalver Elias");
        await AddActiveEmployeeAsync(secondId, "Jenni Chuctaya Vasquez");
        _client.Available[firstId] = Available(firstId, ("legales", 10.00m));
        _client.Available[secondId] = Available(secondId, ("legales", 20.00m));

        var morning = new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero));
        var first = await CreateService(morning).SyncAsync(connectionId: 1);
        Assert.Equal(2, first.BalancesProcessed);
        var callsAfterMorning = _client.AvailableCalls.Count;

        // Nueva instancia del servicio: el ciclo incremental sigue sin tocar saldos.
        var noon = new FixedClock(new DateTimeOffset(2026, 12, 3, 17, 0, 0, TimeSpan.Zero));
        var second = await CreateService(noon).SyncAsync(connectionId: 1);

        Assert.Equal(0, second.BalancesProcessed);
        Assert.Equal(0, second.BalancesSkipped);
        Assert.Equal(callsAfterMorning, _client.AvailableCalls.Count);
    }

    [Fact]
    public async Task SyncAsync_omits_future_hire_from_balance_sync_without_failing()
    {
        const int normalId = 7147;
        const int futureId = 7010;
        await SeedEmployeeAsync(normalId, "Angel Alfredo Peñalver Elias");
        await AddActiveEmployeeAsync(futureId, "Ingreso Futuro", new DateOnly(2026, 12, 17));
        _client.Available[normalId] = Available(normalId, ("legales", 10.00m));
        _client.Available[futureId] = Available(futureId, ("legales", 20.00m));

        var morning = new FixedClock(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero)); // 03:00 Lima
        var result = await CreateService(morning).SyncAsync(connectionId: 1);

        // El ingreso futuro no se consulta, no es fallido y queda registrado como omitido.
        Assert.Equal(0, result.BalancesFailed);
        Assert.Equal(1, result.BalancesOmittedByEligibility);
        Assert.NotNull(result.BalancesOmittedIds);
        Assert.Contains(futureId.ToString(), result.BalancesOmittedIds);
        Assert.DoesNotContain(futureId, _client.AvailableCalls);
        Assert.Equal(1, result.BalancesProcessed);
        Assert.Equal(1, result.BalancesUpdated);

        await using var db = new IbrDbContext(_options);
        var future = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == futureId);
        Assert.Null(future.SaldosBukSyncAt);
    }

    [Fact]
    public async Task SyncAsync_includes_future_hire_in_balance_sync_when_hire_date_arrives()
    {
        const int futureId = 7011;
        await SeedEmployeeAsync(futureId, "Ingreso Programado", new DateOnly(2026, 12, 17));
        _client.Available[futureId] = Available(futureId, ("legales", 15.00m));

        // 2026-12-16 03:00 en Lima: todavía no es elegible para saldos.
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock);

        var before = await service.SyncAsync(connectionId: 1);
        Assert.Equal(1, before.BalancesOmittedByEligibility);
        Assert.Equal(0, before.BalancesProcessed);
        Assert.Equal(0, before.BalancesFailed);
        Assert.DoesNotContain(futureId, _client.AvailableCalls);

        // Al llegar la fecha de ingreso (2026-12-17 en Lima) entra solo al flujo de saldos.
        clock.Advance(TimeSpan.FromDays(1));
        var onHireDate = await service.SyncAsync(connectionId: 1);

        Assert.Equal(0, onHireDate.BalancesOmittedByEligibility);
        Assert.Equal(0, onHireDate.BalancesFailed);
        Assert.Equal(1, onHireDate.BalancesProcessed);
        Assert.Equal(1, onHireDate.BalancesUpdated);
        Assert.Contains(futureId, _client.AvailableCalls);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == futureId);
        Assert.Equal(15.00m, employee.SaldoActualBuk);
        Assert.NotNull(employee.SaldosBukSyncAt);
    }

    [Fact]
    public async Task SyncAsync_omits_future_hire_as_eligibility_without_counting_it_as_failed()
    {
        const int futureHireId = 7010;
        var hireDate = new DateOnly(2026, 12, 17);
        await SeedEmployeeAsync(futureHireId, "Ingreso Futuro", hireDate);

        _client.Earned = [Earned(8, "2026-12-17", 2.5m, proportional: true)];

        var result = await CreateService().SyncAsync(connectionId: 1);

        // El ingreso futuro no se procesa ni se marca como fallido: queda omitido por elegibilidad.
        Assert.Equal(0, result.Failed);
        Assert.Equal(1, result.OmittedByEligibility);
        Assert.NotNull(result.OmittedIds);
        Assert.Contains(futureHireId.ToString(), result.OmittedIds);

        await using var db = new IbrDbContext(_options);
        Assert.Empty(await db.LedgerFinales.Where(row => row.EmployeeId == futureHireId).ToListAsync());
        Assert.Empty(await db.PeriodosApiBuk.Where(row => row.EmployeeId == futureHireId).ToListAsync());
    }

    [Fact]
    public async Task SyncAsync_reports_request_feed_failure_instead_of_success_without_warning()
    {
        _client.RequestsFailure = new HttpRequestException("fallo transitorio simulado de solicitudes");

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(1, result.RequestSyncFailures);
        Assert.Equal(0, result.PlanReconciliationFailures);
        Assert.Equal(1, result.Failed);
    }

    [Fact]
    public async Task SyncAsync_includes_future_hire_automatically_when_hire_date_arrives()
    {
        const int futureHireId = 7011;
        var hireDate = new DateOnly(2026, 12, 17);
        await SeedEmployeeAsync(futureHireId, "Ingreso Programado", hireDate);
        _client.Earned = [Earned(8, "2026-12-17", 2.5m, proportional: true)];

        // 2026-12-16 12:00 en Lima: todavía no es elegible.
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 16, 17, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock);

        var before = await service.SyncAsync(connectionId: 1);
        Assert.Equal(1, before.OmittedByEligibility);
        Assert.Equal(0, before.Failed);
        await using (var db = new IbrDbContext(_options))
        {
            Assert.Empty(await db.LedgerFinales.Where(row => row.EmployeeId == futureHireId).ToListAsync());
        }

        // Al llegar la fecha de ingreso (2026-12-17 en Lima) entra solo al flujo.
        clock.Advance(TimeSpan.FromDays(1));
        var onHireDate = await service.SyncAsync(connectionId: 1);

        Assert.Equal(0, onHireDate.OmittedByEligibility);
        Assert.Equal(0, onHireDate.Failed);
        await using (var db = new IbrDbContext(_options))
        {
            var rows = await db.LedgerFinales.Where(row => row.EmployeeId == futureHireId).ToListAsync();
            Assert.Equal(2, rows.Count);
        }
    }

    [Fact]
    public async Task SyncAsync_full_pass_reads_local_payroll_without_employees_active_or_definitions()
    {
        _client.Available[6887] = Available(6887, ("legales", 10m));

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(0, _client.EmployeesActiveCalls);
        Assert.Equal(0, _client.DefinitionsCalls);
        Assert.Equal(new[] { 6887 }, _client.EarnedCalls);
        Assert.Contains(6887, _client.AvailableCalls);
        Assert.Equal(0, result.Failed);
    }

    [Fact]
    public async Task SyncAsync_incremental_reads_earned_only_for_new_vinculos()
    {
        const int existingId = 7147;
        const int newId = 6761;
        var hireDate = new DateOnly(2026, 8, 1);
        await SeedEmployeeAsync(existingId, "Existente con vínculo", hireDate);

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = existingId,
                Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales,
                Period = "2026-2027",
                Date = hireDate,
                Days = 30m,
                ReferenceType = VacationMovementReference.Manual,
                State = VacationMovementState.Vigente,
                CreatedBy = "tester",
                CreatedAt = DateTime.UtcNow,
                VinculoLaboralId = $"BUK:{existingId}:{hireDate:yyyy-MM-dd}",
                EarningPeriodId = "2026-2027",
                PostingKey = $"V2:{existingId}:30",
                SourceSystem = VacationMovementSource.Buk,
            });
            await seed.SaveChangesAsync();
        }

        var noon = new FixedClock(new DateTimeOffset(2026, 11, 19, 17, 0, 0, TimeSpan.Zero));
        _client.Earned = [];
        await CreateService(noon).SyncAsync(connectionId: 1);
        Assert.Empty(_client.EarnedCalls);

        await AddActiveEmployeeAsync(newId, "Nuevo vínculo", hireDate);
        await CreateService(noon).SyncAsync(connectionId: 1);

        Assert.Equal(new[] { newId }, _client.EarnedCalls);
        Assert.DoesNotContain(existingId, _client.EarnedCalls);
    }

    [Theory]
    [InlineData(7201, "Jairo")]
    [InlineData(7202, "Gunter")]
    public async Task SyncAsync_incremental_persists_full_feed_including_new_consolidated_right(int employeeId, string name)
    {
        await SeedEmployeeAsync(employeeId, name, new DateOnly(2025, 8, 1));
        var priorStart = new DateOnly(2025, 8, 1);
        await using (var seed = new IbrDbContext(_options))
        {
            seed.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = 8,
                PeriodStartDate = priorStart,
                PeriodEndDate = priorStart.AddYears(1).AddDays(-1),
                EarnedDays = 29.75m,
                SyncedAt = DateTime.UtcNow,
            });
            await seed.SaveChangesAsync();
        }

        _client.Earned =
        [
            Earned(8, "2025-08-01", 29.75m),
            Earned(8, "2026-08-01", 30m),
        ];
        var noon = new FixedClock(new DateTimeOffset(2026, 11, 19, 17, 0, 0, TimeSpan.Zero));

        var result = await CreateService(noon).SyncAsync(connectionId: 1);

        Assert.Equal(0, result.Failed);
        Assert.Equal(new[] { employeeId }, _client.EarnedCalls);
        await using var db = new IbrDbContext(_options);
        var rows = await db.PeriodosApiBuk.Where(row => row.EmployeeId == employeeId)
            .OrderBy(row => row.PeriodStartDate).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(29.75m, rows[0].EarnedDays);
        Assert.Equal(30m, rows[1].EarnedDays);
    }

    [Fact]
    public async Task SyncAsync_incremental_updates_consolidated_evidence_and_is_idempotent()
    {
        const int employeeId = 7203;
        var start = new DateOnly(2025, 8, 1);
        await SeedEmployeeAsync(employeeId, "Brayan", start);
        await using (var seed = new IbrDbContext(_options))
        {
            seed.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = 8,
                PeriodStartDate = start,
                PeriodEndDate = start.AddYears(1).AddDays(-1),
                EarnedDays = 29.75m,
                SyncedAt = DateTime.UtcNow,
            });
            await seed.SaveChangesAsync();
        }
        _client.Earned = [Earned(8, "2025-08-01", 29.5833m)];
        var noon = new FixedClock(new DateTimeOffset(2026, 11, 19, 17, 0, 0, TimeSpan.Zero));

        var first = await CreateService(noon).SyncAsync(connectionId: 1);
        DateTime firstSync;
        await using (var verify = new IbrDbContext(_options))
        {
            var row = await verify.PeriodosApiBuk.SingleAsync(row => row.EmployeeId == employeeId);
            Assert.Equal(29.5833m, row.EarnedDays);
            firstSync = row.SyncedAt;
        }

        _client.EarnedCalls.Clear();
        var second = await CreateService(noon).SyncAsync(connectionId: 1);
        await using var final = new IbrDbContext(_options);
        var unchanged = await final.PeriodosApiBuk.SingleAsync(row => row.EmployeeId == employeeId);
        Assert.Equal(0, first.Failed);
        Assert.Equal(0, second.Failed);
        Assert.Equal(firstSync, unchanged.SyncedAt);
        Assert.Equal(29.5833m, unchanged.EarnedDays);
    }

    [Fact]
    public async Task SyncAsync_invalid_feed_preserves_prior_evidence_and_marks_employee_failed()
    {
        const int employeeId = 7204;
        var start = new DateOnly(2025, 8, 1);
        await SeedEmployeeAsync(employeeId, "Feed incompleto", start);
        await using (var seed = new IbrDbContext(_options))
        {
            seed.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = 8,
                PeriodStartDate = start,
                PeriodEndDate = start.AddYears(1).AddDays(-1),
                EarnedDays = 29.75m,
                SyncedAt = DateTime.UtcNow,
            });
            await seed.SaveChangesAsync();
        }
        _client.Earned = [Earned(8, "fecha-inválida", 30m)];
        var noon = new FixedClock(new DateTimeOffset(2026, 11, 19, 17, 0, 0, TimeSpan.Zero));

        var result = await CreateService(noon).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.Failed);
        await using var db = new IbrDbContext(_options);
        var preserved = await db.PeriodosApiBuk.SingleAsync(row => row.EmployeeId == employeeId);
        Assert.Equal(29.75m, preserved.EarnedDays);
        Assert.Equal(start, preserved.PeriodStartDate);
    }

    [Fact]
    public async Task SyncAsync_ambiguous_duplicate_identity_preserves_prior_evidence()
    {
        const int employeeId = 7205;
        var start = new DateOnly(2025, 8, 1);
        await SeedEmployeeAsync(employeeId, "Feed duplicado", start);
        await using (var seed = new IbrDbContext(_options))
        {
            seed.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = 8,
                PeriodStartDate = start,
                PeriodEndDate = start.AddYears(1).AddDays(-1),
                EarnedDays = 29.75m,
                SyncedAt = DateTime.UtcNow,
            });
            await seed.SaveChangesAsync();
        }
        _client.Earned = [Earned(8, "2025-08-01", 30m), Earned(8, "2025-08-01", 31m)];
        var noon = new FixedClock(new DateTimeOffset(2026, 11, 19, 17, 0, 0, TimeSpan.Zero));

        var result = await CreateService(noon).SyncAsync(connectionId: 1);

        Assert.Equal(0, result.Failed);
        Assert.Equal(1, result.AmbiguousEmployees);
        Assert.Equal(1, result.ChangedAmbiguousGroups);
        await using var db = new IbrDbContext(_options);
        var preserved = await db.PeriodosApiBuk.SingleAsync(row => row.EmployeeId == employeeId);
        Assert.Equal(29.75m, preserved.EarnedDays);
    }

    [Theory]
    [InlineData(7206, "Daisy", "22.3333", false)]
    [InlineData(7207, "Martha", "28.08", true)]
    public async Task SyncAsync_preserves_buk_value_and_proportional_classification(
        int employeeId, string name, string daysText, bool proportional)
    {
        var days = decimal.Parse(daysText, System.Globalization.CultureInfo.InvariantCulture);
        var start = new DateOnly(2026, 8, 1);
        await SeedEmployeeAsync(employeeId, name, start);
        _client.Earned = [Earned(8, "2026-08-01", days, proportional)];
        var noon = new FixedClock(new DateTimeOffset(2026, 11, 19, 17, 0, 0, TimeSpan.Zero));

        var result = await CreateService(noon).SyncAsync(connectionId: 1);

        Assert.Equal(0, result.Failed);
        await using var db = new IbrDbContext(_options);
        var row = await db.PeriodosApiBuk.SingleAsync(item => item.EmployeeId == employeeId);
        Assert.Equal(days, row.EarnedDays);
        Assert.Equal(proportional, row.IsProportional);
    }

    [Fact]
    public async Task SyncAsync_incremental_does_not_read_vacations_available()
    {
        await SeedEmployeeAsync(7147, "Sin saldo incremental");
        _client.Available[7147] = Available(7147, ("legales", 10m));

        var noon = new FixedClock(new DateTimeOffset(2026, 11, 19, 17, 0, 0, TimeSpan.Zero));
        var result = await CreateService(noon).SyncAsync(connectionId: 1);

        Assert.Empty(_client.AvailableCalls);
        Assert.Equal(0, result.BalancesProcessed);
    }

    [Fact]
    public async Task SyncEmployeeAsync_resuelve_el_derecho_anual_desde_un_unico_registro_proporcional()
    {
        const int employeeId = 20801;
        await SeedEmployeeAsync(employeeId, "Priscilla Tiempo Parcial", new DateOnly(2026, 1, 1));

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationDefinitions.Add(new VacationDefinition
            {
                DefinitionId = 12,
                Code = "tiempo_parcial_ibr_peru_s_a",
                Name = "Tiempo parcial IBR PERU S.A.",
                VacationTypeCode = "legales",
                VacationTypeName = "Legales",
            });
            var employee = await seed.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
            employee.JornadaHorasSemana = 48;
            employee.DiasVacacionesAnuales = 30m;
            await seed.SaveChangesAsync();
        }

        _client.Earned = [Earned(12, "2026-01-01", 2.82m, proportional: true)];

        await CreateService().SyncEmployeeAsync(connectionId: 1, employeeId);

        await using var db = new IbrDbContext(_options);
        var updated = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Equal(6m, updated.DiasVacacionesAnuales);
    }

    [Fact]
    public async Task SyncEmployeeAsync_no_aplica_30_dias_para_una_politica_desconocida()
    {
        const int employeeId = 20802;
        await SeedEmployeeAsync(employeeId, "Política Desconocida", new DateOnly(2020, 1, 1));
        await SetAnnualDaysAsync(employeeId, 30m);
        _client.Earned = [Earned(99, "2026-01-01", 12m)];

        await CreateService().SyncEmployeeAsync(connectionId: 1, employeeId);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Null(employee.DiasVacacionesAnuales);
    }

    [Fact]
    public async Task SyncEmployeeAsync_no_aplica_una_politica_pendiente_de_confirmacion()
    {
        const int employeeId = 20803;
        await SeedEmployeeAsync(employeeId, "Política Pendiente", new DateOnly(2020, 1, 1));
        await SetAnnualDaysAsync(employeeId, 30m);

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationDefinitions.Add(new VacationDefinition
            {
                DefinitionId = 9,
                Code = "mype_practica",
                Name = "MYPE práctica",
                VacationTypeCode = "legales",
                VacationTypeName = "Legales",
            });
            await seed.SaveChangesAsync();
        }

        _client.Earned = [Earned(9, "2026-01-01", 15m)];

        await CreateService().SyncEmployeeAsync(connectionId: 1, employeeId);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Null(employee.DiasVacacionesAnuales);
    }

    [Fact]
    public async Task SyncEmployeeAsync_resuelve_un_nuevo_empleado_general_con_30_dias()
    {
        const int employeeId = 20806;
        await SeedEmployeeAsync(employeeId, "Nuevo General", new DateOnly(2026, 1, 1));
        _client.Earned = [Earned(8, "2026-01-01", 30m)];

        await CreateService().SyncEmployeeAsync(connectionId: 1, employeeId);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Equal(30m, employee.DiasVacacionesAnuales);
    }

    [Fact]
    public async Task SyncEmployeeAsync_resuelve_la_politica_con_un_proporcional_de_cero_dias()
    {
        const int employeeId = 20804;
        await SeedEmployeeAsync(employeeId, "Ingreso Cero Días", new DateOnly(2026, 1, 1));
        await SetAnnualDaysAsync(employeeId, 30m);

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationDefinitions.Add(new VacationDefinition
            {
                DefinitionId = 12,
                Code = "tiempo_parcial_ibr_peru_s_a",
                Name = "Tiempo parcial IBR PERU S.A.",
                VacationTypeCode = "legales",
                VacationTypeName = "Legales",
            });
            await seed.SaveChangesAsync();
        }

        _client.Earned = [Earned(12, "2026-01-01", 0m, proportional: true)];

        await CreateService().SyncEmployeeAsync(connectionId: 1, employeeId);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Equal(6m, employee.DiasVacacionesAnuales);
    }

    [Fact]
    public async Task SyncAsync_incremental_refresca_la_politica_al_vencer_el_periodo()
    {
        const int employeeId = 20805;
        var hireDate = new DateOnly(2025, 1, 1);
        await SeedEmployeeAsync(employeeId, "Cambio de Política", hireDate);
        await SetAnnualDaysAsync(employeeId, 6m);

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationDefinitions.Add(new VacationDefinition
            {
                DefinitionId = 8,
                Code = "general",
                Name = "General",
                VacationTypeCode = "legales",
                VacationTypeName = "Legales",
            });
            seed.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = 12,
                PeriodStartDate = hireDate,
                EarnedDays = 6m,
            });
            seed.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales,
                Period = "2025-2026",
                EarningPeriodId = "2025-2026",
                VinculoLaboralId = CesesClaves.VinculoLaboralId(employeeId, hireDate),
                Date = hireDate,
                Days = 6m,
                State = VacationMovementState.Vigente,
                ReferenceType = VacationMovementReference.Manual,
                CreatedBy = "tester",
                CreatedAt = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            });
            await seed.SaveChangesAsync();
        }

        _client.Earned = [Earned(8, "2026-01-01", 30m)];
        var clock = new FixedClock(new DateTimeOffset(2026, 1, 2, 17, 0, 0, TimeSpan.Zero));

        await CreateService(clock).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        Assert.Equal(30m, employee.DiasVacacionesAnuales);
    }

    [Fact]
    public async Task SyncAsync_full_pass_persists_consolidated_earned_rows()
    {
        const int employeeId = 20810;
        await SeedEmployeeAsync(employeeId, "Consolidado Persistido", new DateOnly(2020, 1, 1));
        _client.Earned =
        [
            Earned(8, "2025-01-01", 30m),
            Earned(8, "2026-01-01", 0.17m, proportional: true),
        ];

        await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var rows = await db.PeriodosApiBuk
            .Where(row => row.EmployeeId == employeeId)
            .OrderBy(row => row.PeriodStartDate)
            .ToListAsync();
        Assert.Contains(rows, row => row.VacationDefinitionId == 8
                                      && !row.IsProportional
                                      && row.PeriodStartDate == new DateOnly(2025, 1, 1)
                                      && row.EarnedDays == 30m);
        Assert.Contains(rows, row => row.IsProportional
                                      && row.PeriodStartDate == new DateOnly(2026, 1, 1)
                                      && row.EarnedDays == 0.17m);
    }

    [Fact]
    public async Task SyncAsync_Gabriel_consolida_30_sin_descontar_dos_veces_las_truncas()
    {
        const int employeeId = 13553;
        var hireDate = new DateOnly(2022, 12, 5);
        await SeedEmployeeAsync(employeeId, "Gabriel Aniversario", hireDate);
        await SeedGabrielOpeningAsync(employeeId, hireDate);

        _client.Earned =
        [
            Earned(8, "2025-12-05", 30m),
            Earned(8, "2025-12-05", 0m, proportional: true),
            Earned(8, "2026-12-05", 0.17m, proportional: true),
        ];

        var service = CreateService(new FixedClock(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero)));
        await service.SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var closure = await db.VacationClosures.SingleAsync(row => row.EmployeeId == employeeId);
        Assert.Equal(30m, closure.EarnedDays);
        Assert.Equal(1m, closure.TakenDays);
        Assert.Equal(29m, closure.ClosingBalance);

        // No debe existir un asiento Buk que lleve las truncas del período cerrado a cero.
        Assert.False(await db.VacationMovements.AnyAsync(row =>
            row.EmployeeId == employeeId
            && row.Period == "2025-2026"
            && row.Bag == VacationMovementBag.Truncas
            && row.SourceSystem == VacationMovementSource.Buk
            && row.Days == -29.67m));

        var pending = await db.LedgerFinales
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .SumAsync(row => row.PendingBalance);
        Assert.Equal(29.17m, pending);

        // Reejecutar no duplica cierre, reclasificación ni truncas nuevas.
        await service.SyncAsync(connectionId: 1);
        await using var replay = new IbrDbContext(_options);
        Assert.Equal(1, await replay.VacationClosures.CountAsync(row => row.EmployeeId == employeeId));
        Assert.Equal(1, await replay.VacationMovements.CountAsync(row =>
            row.EmployeeId == employeeId
            && row.Period == "2026-2027"
            && row.Bag == VacationMovementBag.Truncas
            && row.SourceSystem == VacationMovementSource.Buk));
    }

    [Fact]
    public async Task SyncAsync_espera_el_consolidado_y_no_pierde_truncas_cuando_llega_tarde()
    {
        const int employeeId = 13554;
        var hireDate = new DateOnly(2022, 12, 5);
        await SeedEmployeeAsync(employeeId, "Consolidado Tardío", hireDate);
        await SeedGabrielOpeningAsync(employeeId, hireDate);

        // Primera corrida: nuevas truncas del período actual, sin derecho consolidado anterior.
        _client.Earned =
        [
            Earned(8, "2025-12-05", 0m, proportional: true),
            Earned(8, "2026-12-05", 0.17m, proportional: true),
        ];
        var service = CreateService(new FixedClock(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero)));
        await service.SyncAsync(connectionId: 1);

        await using (var db = new IbrDbContext(_options))
        {
            Assert.False(await db.VacationClosures.AnyAsync(row => row.EmployeeId == employeeId));
            var openingTruncas = await db.VacationMovements.SingleAsync(row =>
                row.EmployeeId == employeeId
                && row.Period == "2025-2026"
                && row.Bag == VacationMovementBag.Truncas
                && row.ReferenceType == VacationMovementReference.Apertura);
            Assert.Equal(29.67m, openingTruncas.Days);
        }

        // Segunda corrida: llega el derecho consolidado. El cierre se completa sin duplicar truncas.
        _client.Earned =
        [
            Earned(8, "2025-12-05", 30m),
            Earned(8, "2026-12-05", 0.17m, proportional: true),
        ];
        await service.SyncAsync(connectionId: 1);

        await using (var db = new IbrDbContext(_options))
        {
            var closure = await db.VacationClosures.SingleAsync(row => row.EmployeeId == employeeId);
            Assert.Equal(30m, closure.EarnedDays);
            Assert.Equal(29m, closure.ClosingBalance);
            Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
                row.EmployeeId == employeeId
                && row.Period == "2026-2027"
                && row.Bag == VacationMovementBag.Truncas
                && row.SourceSystem == VacationMovementSource.Buk));
        }
    }

    [Fact]
    public async Task SyncAsync_consolida_el_nominal_de_6_dias_para_tiempo_parcial()
    {
        const int employeeId = 20811;
        var hireDate = new DateOnly(2021, 1, 1);
        await SeedEmployeeAsync(employeeId, "Parcial Aniversario", hireDate);

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationDefinitions.Add(new VacationDefinition
            {
                DefinitionId = 12,
                Code = "tiempo_parcial_ibr_peru_s_a",
                Name = "Tiempo parcial IBR PERU S.A.",
                VacationTypeCode = "legales",
                VacationTypeName = "Legales",
            });
            seed.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.Truncas,
                Period = "2025-2026",
                EarningPeriodId = "2025-2026",
                VinculoLaboralId = CesesClaves.VinculoLaboralId(employeeId, hireDate),
                Date = new DateOnly(2025, 1, 1),
                Days = 5m,
                ReferenceType = VacationMovementReference.Apertura,
                SourceRecordKey = VacationOpeningComponent.Truncas,
                SourceSystem = VacationMovementSource.Opening,
                State = VacationMovementState.Vigente,
                CreatedBy = "tester",
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            });
            await seed.SaveChangesAsync();
        }

        _client.Earned =
        [
            Earned(12, "2025-01-01", 6m),
        ];

        await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var closure = await db.VacationClosures.SingleAsync(row => row.EmployeeId == employeeId);
        Assert.Equal(6m, closure.EarnedDays);
        Assert.Equal(0m, closure.TakenDays);
        Assert.Equal(6m, closure.ClosingBalance);
    }

    [Fact]
    public async Task SyncAsync_consolida_derecho_reducido_29_9167_sin_convertirlo_a_30()
    {
        const int employeeId = 20812;
        var hireDate = new DateOnly(2020, 3, 31);
        await SeedEmployeeAsync(employeeId, "Derecho Reducido", hireDate);

        await using (var seed = new IbrDbContext(_options))
        {
            seed.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.Truncas,
                Period = "2025-2026",
                EarningPeriodId = "2025-2026",
                VinculoLaboralId = CesesClaves.VinculoLaboralId(employeeId, hireDate),
                Date = new DateOnly(2026, 3, 31),
                Days = 29.9167m,
                ReferenceType = VacationMovementReference.Apertura,
                SourceRecordKey = VacationOpeningComponent.Truncas,
                SourceSystem = VacationMovementSource.Opening,
                State = VacationMovementState.Vigente,
                CreatedBy = "tester",
                CreatedAt = new DateTime(2026, 3, 31, 0, 0, 0, DateTimeKind.Utc),
            });
            await seed.SaveChangesAsync();
        }

        _client.Earned = [Earned(8, "2025-03-31", 29.9167m)];

        await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var closure = await db.VacationClosures.SingleAsync(row => row.EmployeeId == employeeId);
        Assert.NotEqual(30m, closure.EarnedDays);
        // La precisión unificada conserva el derecho Buk de cuatro decimales.
        Assert.Equal(29.9167m, closure.EarnedDays);
    }

    [Fact]
    public async Task SyncAsync_respuesta_vacia_no_elimina_la_evidencia_previa()
    {
        const int employeeId = 20813;
        await SeedEmployeeAsync(employeeId, "Evidencia Previa", new DateOnly(2020, 1, 1));
        await using (var seed = new IbrDbContext(_options))
        {
            seed.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2025, 1, 1),
                EarnedDays = 30m,
                IsProportional = false,
                SyncedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            });
            await seed.SaveChangesAsync();
        }

        _client.Earned = [];
        await CreateService(new FixedClock(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero)))
            .SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        Assert.Equal(1, await db.PeriodosApiBuk.CountAsync(row => row.EmployeeId == employeeId));
    }

    private async Task SeedGabrielOpeningAsync(int employeeId, DateOnly hireDate)
    {
        const string period = "2025-2026";
        var vinculo = CesesClaves.VinculoLaboralId(employeeId, hireDate);
        await using var db = new IbrDbContext(_options);
        db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.Truncas,
                Period = period,
                EarningPeriodId = period,
                VinculoLaboralId = vinculo,
                Date = new DateOnly(2025, 12, 5),
                Days = 29.67m,
                ReferenceType = VacationMovementReference.Apertura,
                SourceRecordKey = VacationOpeningComponent.Truncas,
                SourceSystem = VacationMovementSource.Opening,
                State = VacationMovementState.Vigente,
                CreatedBy = "tester",
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            },
            new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Goce,
                Bag = VacationMovementBag.Legales,
                Period = period,
                EarningPeriodId = period,
                VinculoLaboralId = vinculo,
                Date = new DateOnly(2026, 6, 1),
                Days = -1m,
                ReferenceType = VacationMovementReference.Manual,
                State = VacationMovementState.Vigente,
                CreatedBy = "tester",
                CreatedAt = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            });
        await db.SaveChangesAsync();
    }

    private async Task SetAnnualDaysAsync(int employeeId, decimal? days)
    {
        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == employeeId);
        employee.DiasVacacionesAnuales = days;
        await db.SaveChangesAsync();
    }

    private async Task AddActiveEmployeeAsync(int employeeId, string fullName, DateOnly? hireDate = null)
    {
        await using var db = new IbrDbContext(_options);
        if (!await db.Employees.AnyAsync(candidate => candidate.EmployeeId == employeeId))
        {
            db.Employees.Add(new Employee
            {
                EmployeeId = employeeId,
                CompanyId = 2,
                FullName = fullName,
                Email = $"{employeeId}@example.test",
                Status = "activo",
                HireDate = hireDate,
                LastSyncAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        _client.Active.Add(new BukEmployee { Id = employeeId, FullName = fullName });
    }

    private async Task<T> ReadAsync<T>(Func<IbrDbContext, Task<T>> query)
    {
        await using var db = new IbrDbContext(_options);
        return await query(db);
    }

    private static BukVacationsAvailable Available(
        int employeeId,
        params (string Name, decimal Stock)[] stocks) => new()
        {
            EmployeeId = employeeId,
            Vacations = stocks
                .Select(stock => new BukVacationStock { Name = stock.Name, Stock = stock.Stock })
                .ToList(),
        };

    private VacationSyncService CreateService(
        TimeProvider? clock = null,
        Action<BukOptions>? configure = null,
        VacationBukLedgerOptions? bukLedger = null,
        IVacationBukLedgerPostingService? bukPosting = null)
    {
        var options = new BukOptions { CompanyId = 2, MaxDegreeOfParallelism = 1 };
        configure?.Invoke(options);
        return new VacationSyncService(
            new TestDbContextFactory(_options),
            _client,
            Options.Create(options),
            NullLogger<VacationSyncService>.Instance,
            clock ?? Clock,
            bukLedger: bukLedger is null ? null : Options.Create(bukLedger),
            bukPosting: bukPosting);
    }

    private async Task SeedV2OpeningAsync(int employeeId, DateOnly hireDate, bool blocked)
    {
        const string period = "2025-2026";
        var vinculo = $"BUK:{employeeId}:{hireDate:yyyy-MM-dd}";
        var createdAt = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);

        await using var db = new IbrDbContext(_options);
        foreach (var other in await db.Employees.Where(employee => employee.EmployeeId != employeeId).ToListAsync())
        {
            other.Status = "inactivo";
        }

        db.Employees.Add(new Employee
        {
            EmployeeId = employeeId,
            CompanyId = 2,
            FullName = "Cierre V2",
            Email = $"{employeeId}@example.test",
            Status = "activo",
            HireDate = hireDate,
            LastSyncAt = DateTime.UtcNow,
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = employeeId,
            Period = period,
            PeriodStartDate = hireDate,
            PeriodEndDate = hireDate.AddYears(1).AddDays(-1),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 0m,
            TakenDays = 4m,
            TruncatedDays = 10m,
            PendingBalance = 26m,
            IsCurrent = true,
            Confidence = blocked ? "Baja" : null,
            CalculatedAt = createdAt,
        });
        db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.Legales,
                Period = period,
                Date = hireDate,
                Days = 20m,
                ReferenceType = VacationMovementReference.Apertura,
                State = VacationMovementState.Vigente,
                CreatedBy = "tester",
                CreatedAt = createdAt,
                VinculoLaboralId = vinculo,
                EarningPeriodId = period,
                PostingKey = $"Opening:{employeeId}:Derechos",
                SourceSystem = VacationMovementSource.Opening,
                SourceRecordKey = VacationOpeningComponent.Derechos,
                ReviewState = blocked ? VacationOpeningReviewPolicy.ReviewState : null,
            },
            new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.Truncas,
                Period = period,
                Date = hireDate,
                Days = 10m,
                ReferenceType = VacationMovementReference.Apertura,
                State = VacationMovementState.Vigente,
                CreatedBy = "tester",
                CreatedAt = createdAt,
                VinculoLaboralId = vinculo,
                EarningPeriodId = period,
                PostingKey = $"Opening:{employeeId}:Truncas",
                SourceSystem = VacationMovementSource.Opening,
                SourceRecordKey = VacationOpeningComponent.Truncas,
            },
            new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Goce,
                Bag = null,
                Period = null,
                Date = hireDate,
                Days = -4m,
                ReferenceType = VacationMovementReference.Apertura,
                State = VacationMovementState.Vigente,
                CreatedBy = "tester",
                CreatedAt = createdAt,
                VinculoLaboralId = vinculo,
                EarningPeriodId = period,
                PostingKey = $"Opening:{employeeId}:GoceSolicitud",
                SourceSystem = VacationMovementSource.Opening,
                SourceRecordKey = VacationOpeningComponent.GoceSolicitud,
            });
        await db.SaveChangesAsync();

        _client.Active.Clear();
        _client.Active.Add(new BukEmployee { Id = employeeId, FullName = "Cierre V2" });
        _client.Earned =
        [
            Earned(8, hireDate.ToString("yyyy-MM-dd"), 30m),
            Earned(8, "2026-08-01", 2.5m, proportional: true),
        ];
    }

    private async Task SeedEmployeeAsync(int employeeId, string fullName, DateOnly? hireDate = null)
    {
        await using var db = new IbrDbContext(_options);
        foreach (var other in await db.Employees.Where(employee => employee.EmployeeId != employeeId).ToListAsync())
        {
            other.Status = "inactivo";
        }

        db.Employees.Add(new Employee
        {
            EmployeeId = employeeId,
            CompanyId = 2,
            FullName = fullName,
            Email = $"{employeeId}@example.test",
            Status = "activo",
            HireDate = hireDate,
            LastSyncAt = DateTime.Now,
        });
        await db.SaveChangesAsync();

        _client.Active.Clear();
        _client.Active.Add(new BukEmployee { Id = employeeId, FullName = fullName });
        _client.Earned = [];
    }

    private static VacationRequest Request(
        int id,
        int employeeId,
        string start,
        string end,
        decimal days,
        string status,
        bool audit,
        string? requestedAt = null,
        string? approvedAt = null) => new()
        {
            VacationId = id,
            EmployeeId = employeeId,
            StartDate = DateOnly.Parse(start),
            EndDate = DateOnly.Parse(end),
            CalendarDays = days,
            WorkingDays = days,
            Status = status,
            VacationTypeId = 4,
            CreatedAt = DateTime.UtcNow,
            RequestedAt = requestedAt is null ? null : DateTime.Parse(requestedAt),
            ApprovedAt = approvedAt is null ? null : DateTime.Parse(approvedAt),
            RequiereAuditoria = audit,
            FechaDeteccionAnulacion = audit ? DateTime.UtcNow : null,
        };

    private static BukVacationRequest BukRequest(
        int id,
        int employeeId,
        string start,
        string end,
        string status,
        string? requestedAt = null) => new()
        {
            Id = id,
            EmployeeId = employeeId,
            StartDate = start,
            EndDate = end,
            CalendarDays = DateOnly.Parse(end).DayNumber - DateOnly.Parse(start).DayNumber + 1,
            WorkingDays = DateOnly.Parse(end).DayNumber - DateOnly.Parse(start).DayNumber + 1,
            Status = status,
            VacationTypeId = 4,
            RequestedAt = requestedAt is null ? null : DateTime.Parse(requestedAt),
        };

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

    private sealed class BlockingEarnedSaveInterceptor : SaveChangesInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context?.ChangeTracker.Entries<VacationApiBuk>()
                    .Any(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted) == true)
            {
                Entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return result;
        }
    }

    private sealed class FakeBukApiClient : IBukApiClient
    {
        public List<BukEmployee> Active { get; } = [];

        public List<BukEarnedVacation> Earned { get; set; } = [];

        public List<BukVacationRequest> Requests { get; set; } = [];
        public Exception? RequestsFailure { get; set; }

        public int EmployeesActiveCalls { get; private set; }

        public int DefinitionsCalls { get; private set; }

        public List<int> EarnedCalls { get; } = [];

        /// <summary>Solicitudes que solo aparecen al consultar explícitamente status=approved.</summary>
        public List<BukVacationRequest> ApprovedFeed { get; } = [];

        /// <summary>Respuestas de <c>vacations_available</c> por EmployeeID.</summary>
        public Dictionary<int, BukVacationsAvailable> Available { get; } = [];

        /// <summary>EmployeeIDs consultados en <c>vacations_available</c>, en orden de llamada.</summary>
        public List<int> AvailableCalls { get; } = [];

        /// <summary>EmployeeIDs que fallan de forma transitoria en <c>vacations_available</c>.</summary>
        public HashSet<int> AvailableFailures { get; } = [];

        /// <summary>Respuestas de la consulta individual (GET vacations/{id}); simula huecos de paginación.</summary>
        public Dictionary<int, BukVacationRequest> IndividualRequests { get; } = [];

        /// <summary>Si devuelve una excepción, la consulta individual falla de forma transitoria.</summary>
        public Func<int, Exception?>? IndividualFailure { get; set; }

        public Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukArea>>([]);

        public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukCargo>>([]);

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken)
        {
            EmployeesActiveCalls++;
            return Task.FromResult<IReadOnlyList<BukEmployee>>(Active);
        }

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(
            int connectionId, string path, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEmployee>>(Active);

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(
            int connectionId, string documentNumber, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEmployee>>(
                Active.Where(employee => employee.DocumentNumber == documentNumber).ToList());

        public Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult(Active.SingleOrDefault(employee => employee.Id == employeeId));

        public Task<BukEmployeeLookup> LookupEmployeeAsync(
            int connectionId, int employeeId, CancellationToken cancellationToken)
        {
            var active = Active.SingleOrDefault(employee => employee.Id == employeeId);
            return Task.FromResult(active is null
                ? new BukEmployeeLookup(BukEmployeeLookupStatus.NotFound)
                : new BukEmployeeLookup(BukEmployeeLookupStatus.Found, active));
        }

        public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(
            int connectionId, int employeeId, CancellationToken cancellationToken)
        {
            EarnedCalls.Add(employeeId);
            return Task.FromResult<IReadOnlyList<BukEarnedVacation>>(Earned);
        }

        public BukVacationRequestFilter? LastFilter { get; private set; }

        public List<BukVacationRequestFilter?> Filters { get; } = [];

        public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(
            int connectionId, BukVacationRequestFilter? filter, CancellationToken cancellationToken)
        {
            if (RequestsFailure is { } failure) return Task.FromException<IReadOnlyList<BukVacationRequest>>(failure);
            LastFilter = filter;
            Filters.Add(filter);
            if (string.Equals(filter?.Status, "approved", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<IReadOnlyList<BukVacationRequest>>(
                    Requests.Where(request => request.Status == "approved").Concat(ApprovedFeed).ToList());
            }

            return Task.FromResult<IReadOnlyList<BukVacationRequest>>(Requests);
        }

        public Task<BukVacationRequest?> GetRequestedVacationAsync(
            int connectionId, int vacationId, CancellationToken cancellationToken)
        {
            if (IndividualFailure?.Invoke(vacationId) is { } exception) throw exception;
            if (IndividualRequests.TryGetValue(vacationId, out var individual))
            {
                return Task.FromResult<BukVacationRequest?>(individual);
            }

            return Task.FromResult(Requests.SingleOrDefault(request => request.Id == vacationId));
        }

        public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukCompany>>([]);

        public Task<BukVacationsAvailable?> GetAvailableVacationsAsync(
            int connectionId, int employeeId, CancellationToken cancellationToken)
        {
            AvailableCalls.Add(employeeId);
            if (AvailableFailures.Contains(employeeId))
            {
                return Task.FromException<BukVacationsAvailable?>(
                    new HttpRequestException("fallo transitorio simulado de vacations_available"));
            }

            return Task.FromResult(Available.TryGetValue(employeeId, out var available)
                ? available
                : null);
        }

        public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(
            int connectionId, CancellationToken cancellationToken)
        {
            DefinitionsCalls++;
            return Task.FromResult<IReadOnlyList<BukVacationDefinition>>([]);
        }
    }
}

