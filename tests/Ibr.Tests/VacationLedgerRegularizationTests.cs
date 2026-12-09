using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ibr.Tests;

/// <summary>
/// Integración real: ejecuta los motores contables (movimientos + proyección) y verifica C4.
/// Escenario sintético que replica Rafael: goce de 29 d mal atribuido al período posterior,
/// trunca C3 7.92 y derecho ganado 29.75 en el período anterior.
/// </summary>
public sealed class VacationLedgerRegularizationTests : IAsyncLifetime
{
    private const int EmployeeId = 16902;
    private const int VacationId = 32733;
    private const string Vinculo = "BUK:16902:2025-09-01";
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 9, 17, 0, 0, TimeSpan.Zero));
    private DbContextOptions<IbrDbContext> _options = null!;
    private TestFactory _factory = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => _clock.GetUtcNow().UtcDateTime);
        _connection.CreateFunction("sysutcdatetime", () => _clock.GetUtcNow().UtcDateTime);
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _factory = new TestFactory(_options);
        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Regularizacion_reaplica_FIFO_posta_trunca_C3_y_actualiza_C4_sin_duplicar()
    {
        var goceId = await SeedAsync();
        var service = CreateService();

        // Dry-run: detecta la reasignación FIFO y NO escribe.
        var dry = Assert.Single((await service.RunAsync([EmployeeId], apply: false)).Employees);
        Assert.Equal(1, dry.FifoReassignments);
        Assert.Equal(7.9200m, dry.TruncasC3);
        await using (var afterDry = new IbrDbContext(_options))
        {
            Assert.Equal(2, await afterDry.VacationMovements.CountAsync(row => row.EmployeeId == EmployeeId));
            Assert.False(await afterDry.VacationMovements.AnyAsync(row => row.Type == VacationMovementType.Truncas));
        }

        // APPLY atómico: confianza + FIFO + trunca + C4.
        var plan = Assert.Single((await service.RunAsync([EmployeeId], apply: true)).Employees);
        Assert.Equal(1, plan.FifoReassignments);

        await using (var db = new IbrDbContext(_options))
        {
            // FIFO: goce original revertido y nuevo goce asignado al período elegible; total efectivo 29.
            Assert.True(await db.VacationMovements.AnyAsync(row =>
                row.ReversalOfMovementId == goceId && row.State == VacationMovementState.Vigente));
            Assert.True(await db.VacationMovements.AnyAsync(row =>
                row.PostingKey == $"RegFifo:{goceId}:fix" && row.State == VacationMovementState.Vigente));
            Assert.True(await db.VacationRequestAssignments.AnyAsync(row =>
                row.VacationId == VacationId && row.Period == "2025-2026" && row.Days == 29m));
            var goceNet = await db.VacationMovements
                .Where(row => row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Goce
                              && row.State == VacationMovementState.Vigente)
                .SumAsync(row => row.Days);
            Assert.Equal(-29m, goceNet); // -29 efectivo (original -29 + reverso +29 + nuevo -29)

            // Trunca C3 posteada una sola vez.
            Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
                row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Truncas
                && row.Bag == VacationMovementBag.Truncas && row.Days == 7.92m
                && row.State == VacationMovementState.Vigente));

            // C4 reproyectado: 0.75 pendiente + 7.92 truncas = 8.67.
            var legales = await db.LedgerFinales.AsNoTracking()
                .Where(row => row.EmployeeId == EmployeeId && row.IsCurrent
                              && row.BagType == VacationLedgerCategory.Legales && row.Period == "2025-2026")
                .SumAsync(row => row.PendingBalance);
            var truncas = await db.LedgerFinales.AsNoTracking()
                .Where(row => row.EmployeeId == EmployeeId && row.IsCurrent && row.BagType == VacationLedgerCategory.Legales)
                .SumAsync(row => row.TruncatedDays);
            Assert.Equal(0.75m, decimal.Round(legales, 4));
            Assert.Equal(7.92m, decimal.Round(truncas, 4));
            Assert.Equal(8.67m, decimal.Round(legales + truncas, 4));
        }

        // Idempotencia: repetir APPLY no reasigna ni duplica.
        var replayPlan = Assert.Single((await service.RunAsync([EmployeeId], apply: true)).Employees);
        Assert.Equal(0, replayPlan.FifoReassignments);
        await using (var replay = new IbrDbContext(_options))
        {
            Assert.Equal(1, await replay.VacationMovements.CountAsync(row =>
                row.PostingKey == $"RegFifo:{goceId}:fix" && row.State == VacationMovementState.Vigente));
            Assert.Equal(1, await replay.VacationMovements.CountAsync(row =>
                row.Type == VacationMovementType.Truncas && row.Days == 7.92m
                && row.State == VacationMovementState.Vigente));
        }
    }

    [Fact]
    public async Task Fallo_en_la_actualizacion_revierte_FIFO_trunca_y_confianza_sin_dejar_parciales()
    {
        var goceId = await SeedAsync();
        var interceptor = new ThrowOnNthSaveChanges(3);
        var options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(interceptor)
            .Options;
        var service = new VacationLedgerRegularizationService(new TestFactory(options), _clock);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync([EmployeeId], apply: true));

        await using var db = new IbrDbContext(_options);
        // FIFO revertido: sin reverso ni nuevo goce.
        Assert.False(await db.VacationMovements.AnyAsync(row => row.ReversalOfMovementId == goceId));
        Assert.False(await db.VacationMovements.AnyAsync(row => row.PostingKey == $"RegFifo:{goceId}:fix"));
        // Trunca revertida y confianza intacta.
        Assert.False(await db.VacationMovements.AnyAsync(row => row.Type == VacationMovementType.Truncas));
        Assert.Equal("Baja", (await db.LedgerFinales.SingleAsync(row =>
            row.EmployeeId == EmployeeId && row.IsCurrent && row.BagType == VacationLedgerCategory.Legales
            && row.Period == "2025-2026")).Confidence);
        // Asignación original intacta.
        Assert.True(await db.VacationRequestAssignments.AnyAsync(row =>
            row.VacationId == VacationId && row.Period == "2026-2027" && row.Days == 29m));
    }

    [Fact]
    public async Task Apertura_Ajuste_mas_C3_registra_solo_la_diferencia()
    {
        await SeedC3AndOpeningTruncaAsync(openingTruncas: 7.25m);

        var dry = Assert.Single((await CreateService().RunAsync([EmployeeId], apply: false)).Employees);
        Assert.Equal(7.9200m, dry.TruncasC3);
        Assert.Equal(7.2500m, dry.ReconocidasMovimientos);
        Assert.Equal(0.6700m, dry.TruncasDelta);
        Assert.Equal(29.7500m, dry.GanadasC3);
        Assert.Equal(29.7500m, dry.DerechoPendiente);
        Assert.Equal(37.6700m, dry.SaldoFuncional);

        await using (var beforeApply = new IbrDbContext(_options))
            Assert.False(await beforeApply.VacationMovements.AnyAsync(row =>
                row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Truncas));

        var applied = Assert.Single((await CreateService().RunAsync([EmployeeId], apply: true)).Employees);
        Assert.Equal(0.6700m, applied.TruncasDelta);

        await using (var db = new IbrDbContext(_options))
        {
            var delta = await db.VacationMovements.SingleAsync(row =>
                row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Truncas
                && row.State == VacationMovementState.Vigente);
            Assert.Equal(0.67m, delta.Days);

            var recognized = VacationTruncasRecognition.SumRecognized(
                await db.VacationMovements.AsNoTracking()
                    .Where(row => row.EmployeeId == EmployeeId).ToListAsync());
            Assert.Equal(7.92m, recognized);
        }

        // Reejecución: ya reconocido 7.92, no duplica ni crea otro asiento.
        var replay = Assert.Single((await CreateService().RunAsync([EmployeeId], apply: true)).Employees);
        Assert.Equal(0m, replay.TruncasDelta);
        await using var afterReplay = new IbrDbContext(_options);
        Assert.Equal(1, await afterReplay.VacationMovements.CountAsync(row =>
            row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Truncas));
    }

    [Fact]
    public async Task C3_igual_a_lo_reconocido_no_genera_movimiento()
    {
        await SeedC3AndOpeningTruncaAsync(openingTruncas: 7.92m);

        var dry = Assert.Single((await CreateService().RunAsync([EmployeeId], apply: false)).Employees);
        Assert.Equal(0m, dry.TruncasDelta);

        await CreateService().RunAsync([EmployeeId], apply: true);

        await using var db = new IbrDbContext(_options);
        Assert.False(await db.VacationMovements.AnyAsync(row =>
            row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Truncas));
    }

    [Fact]
    public async Task Historico_Baja_con_C3_valido_actualiza_la_trunca_del_periodo_actual()
    {
        // C4 histórico difiere de C3: la confianza propuesta es Baja, pero la trunca actual
        // informada por Buk sigue siendo evidencia válida y debe actualizarse.
        await SeedC3AndOpeningTruncaAsync(openingTruncas: 7.25m, c4Earned: 28.00m, confidence: "Baja");

        var dry = Assert.Single((await CreateService().RunAsync([EmployeeId], apply: false)).Employees);
        Assert.Equal(VacationConfidenceReevaluation.Baja, dry.ProposedConfidence);
        Assert.Equal(0.6700m, dry.TruncasDelta);

        await CreateService().RunAsync([EmployeeId], apply: true);

        await using var db = new IbrDbContext(_options);
        Assert.True(await db.VacationMovements.AnyAsync(row =>
            row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Truncas
            && row.Days == 0.67m && row.State == VacationMovementState.Vigente));
        // La revisión histórica no se relaja automáticamente.
        Assert.Equal("Baja", (await db.LedgerFinales.SingleAsync(row =>
            row.EmployeeId == EmployeeId && row.BagType == VacationLedgerCategory.Legales)).Confidence);
    }

    [Fact]
    public async Task Sin_evidencia_C3_no_contabiliza()
    {
        await using (var db = new IbrDbContext(_options))
        {
            db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            db.Employees.Add(new Employee
            {
                EmployeeId = EmployeeId, CompanyId = 2, FullName = "Rafael",
                Email = "16902@example.test", HireDate = new DateOnly(2025, 9, 1), Status = "activo",
            });
            await db.SaveChangesAsync();
        }

        var plan = Assert.Single((await CreateService().RunAsync([EmployeeId], apply: true)).Employees);
        Assert.Equal(0m, plan.TruncasDelta);
        Assert.Contains("Sin evidencia C3", plan.Reason);

        await using var check = new IbrDbContext(_options);
        Assert.False(await check.VacationMovements.AnyAsync(row => row.EmployeeId == EmployeeId));
    }

    [Fact]
    public async Task Compensacion_historica_omitida_reduce_la_bolsa_y_reproyecta_C4_sin_duplicar()
    {
        await using (var db = new IbrDbContext(_options))
        {
            db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            db.Employees.Add(new Employee
            {
                EmployeeId = EmployeeId, CompanyId = 2, FullName = "Fabrizio",
                Email = "16902@example.test", Status = "activo", HireDate = new DateOnly(2025, 9, 1),
            });
            db.VacationMovements.AddRange(
                new VacationMovement
                {
                    EmployeeId = EmployeeId, Type = VacationMovementType.Devengo,
                    Bag = VacationMovementBag.Legales, Period = "2025-2026",
                    EarningPeriodId = "2025-2026", Date = new DateOnly(2025, 9, 1), Days = 30m,
                    State = VacationMovementState.Vigente, VinculoLaboralId = Vinculo,
                    CreatedBy = "test", CreatedAt = _clock.UtcStamp(), PostingKey = "Dev:legales:16902",
                },
                new VacationMovement
                {
                    EmployeeId = EmployeeId, Type = VacationMovementType.Devengo,
                    Bag = VacationMovementBag.LegalesVencidas, Period = "2024-2025",
                    EarningPeriodId = "2024-2025", Date = new DateOnly(2025, 1, 1), Days = 20m,
                    State = VacationMovementState.Vigente, VinculoLaboralId = Vinculo,
                    CreatedBy = "test", CreatedAt = _clock.UtcStamp(), PostingKey = "Dev:vencidas:16902",
                });
            await db.SaveChangesAsync();
        }

        var service = CreateService();
        var input = new VacationRegularizedCompensation(
            EmployeeId, Vinculo, "2024-2025", "2024-2025", VacationMovementBag.LegalesVencidas,
            10m, _clock.PeruToday(), "Compensación histórica omitida", "Acta RRHH 2024",
            "remuneraciones@example.test", "op-comp-16902");

        var movement = await service.RegistrarCompensacionAsync(input);
        Assert.Equal(-10m, movement.Days);

        await using (var db = new IbrDbContext(_options))
        {
            var vencidas = await db.LedgerFinales.AsNoTracking()
                .Where(row => row.EmployeeId == EmployeeId && row.IsCurrent
                              && row.BagType == VacationLedgerCategory.LegalesVencidas && row.Period == "2024-2025")
                .ToListAsync();
            Assert.Equal(10m, decimal.Round(vencidas.Sum(row => row.PendingBalance), 4));
            Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
                row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Compensacion
                && row.Bag == VacationMovementBag.LegalesVencidas));
            var compensation = await db.VacationMovements.AsNoTracking().SingleAsync(row =>
                row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Compensacion);
            Assert.Equal("remuneraciones@example.test", compensation.CreatedBy);
            Assert.Equal("Compensación histórica omitida", compensation.Reason);
            Assert.Equal("Regularizacion:Compensacion:op-comp-16902", compensation.PostingKey);
            Assert.Equal("Regularizacion:Compensacion:Acta RRHH 2024", compensation.SourceRecordKey);
            Assert.NotEqual(default, compensation.CreatedAt);
        }

        // Reejecución idempotente por OperationId: no duplica la compensación.
        await service.RegistrarCompensacionAsync(input);
        await using (var replay = new IbrDbContext(_options))
            Assert.Equal(1, await replay.VacationMovements.CountAsync(row =>
                row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Compensacion));
    }

    private async Task SeedC3AndOpeningTruncaAsync(
        decimal openingTruncas,
        decimal? c4Earned = 29.75m,
        string confidence = "Alta")
    {
        await using var db = new IbrDbContext(_options);
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId, CompanyId = 2, FullName = "Rafael",
            Email = "16902@example.test", Status = "activo", HireDate = new DateOnly(2025, 9, 1),
        });
        db.PeriodosApiBuk.AddRange(
            new VacationApiBuk
            {
                EmployeeId = EmployeeId, VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2025, 9, 1), PeriodEndDate = new DateOnly(2026, 8, 31),
                EarnedDays = 29.75m, IsProportional = false, SyncedAt = _clock.UtcStamp(),
            },
            new VacationApiBuk
            {
                EmployeeId = EmployeeId, VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2026, 9, 1), PeriodEndDate = new DateOnly(2027, 8, 31),
                EarnedDays = 7.92m, IsProportional = true, SyncedAt = _clock.UtcStamp(),
            });
        db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Ajuste,
            Bag = VacationMovementBag.Truncas,
            Period = "2026-2027",
            EarningPeriodId = "2026-2027",
            Date = new DateOnly(2026, 9, 1),
            Days = openingTruncas,
            State = VacationMovementState.Vigente,
            ReferenceType = VacationMovementReference.Apertura,
            SourceRecordKey = VacationOpeningComponent.Truncas,
            VinculoLaboralId = Vinculo,
            CreatedBy = "test",
            CreatedAt = _clock.UtcStamp(),
            PostingKey = $"Opening:Truncas:{Guid.NewGuid():N}",
        });
        if (c4Earned is { } earned)
        {
            db.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = EmployeeId,
                Period = "2025-2026",
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = earned,
                PendingBalance = earned,
                IsCurrent = true,
                CalculatedAt = _clock.UtcStamp(),
                Confidence = confidence,
                VinculoLaboralId = Vinculo,
                EarningPeriodId = "2025-2026",
            });
        }

        await db.SaveChangesAsync();
    }

    private VacationLedgerRegularizationService CreateService() =>
        new(_factory, _clock);

    private async Task<int> SeedAsync()
    {
        await using var db = new IbrDbContext(_options);
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId,
            CompanyId = 2,
            FullName = "Rafael",
            Email = "16902@example.test",
            Status = "activo",
            HireDate = new DateOnly(2025, 9, 1),
        });

        db.PeriodosApiBuk.Add(new VacationApiBuk
        {
            EmployeeId = EmployeeId, VacationDefinitionId = 8, PeriodStartDate = new DateOnly(2025, 9, 1),
            PeriodEndDate = new DateOnly(2026, 8, 31), EarnedDays = 29.75m, IsProportional = false,
            SyncedAt = _clock.UtcStamp(),
        });
        db.PeriodosApiBuk.Add(new VacationApiBuk
        {
            EmployeeId = EmployeeId, VacationDefinitionId = 8, PeriodStartDate = new DateOnly(2026, 9, 1),
            PeriodEndDate = new DateOnly(2027, 8, 31), EarnedDays = 7.92m, IsProportional = true,
            SyncedAt = _clock.UtcStamp(),
        });

        db.VacationRequests.Add(new VacationRequest
        {
            VacationId = VacationId, EmployeeId = EmployeeId,
            StartDate = new DateOnly(2026, 11, 2), EndDate = new DateOnly(2026, 11, 30),
            CalendarDays = 29m, WorkingDays = 21m, Status = "approved",
            EstadoMapeo = VacationRequestMapeoEstado.Mapeada, RequiereAuditoria = false,
        });

        db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId, Type = VacationMovementType.Devengo, Bag = VacationMovementBag.Legales,
            Period = "2025-2026", Date = new DateOnly(2026, 9, 1), Days = 29.75m,
            State = VacationMovementState.Vigente, CreatedBy = "test", CreatedAt = _clock.UtcStamp(),
            VinculoLaboralId = Vinculo, EarningPeriodId = "2025-2026", PostingKey = "Open:Devengo:16902",
            SourceSystem = VacationMovementSource.Opening, ReviewState = "Aprobado", Reason = "Apertura",
        });
        var goce = new VacationMovement
        {
            EmployeeId = EmployeeId, Type = VacationMovementType.Goce, Bag = VacationMovementBag.Legales,
            Period = null, Date = new DateOnly(2026, 11, 2), Days = -29m,
            ReferenceType = "Solicitud", ReferenceId = VacationId,
            State = VacationMovementState.Vigente, CreatedBy = "test", CreatedAt = _clock.UtcStamp(),
            VinculoLaboralId = Vinculo, EarningPeriodId = "2026-2027", PostingKey = "Open:Goce:32733",
            SourceSystem = VacationMovementSource.Opening, ReviewState = "Aprobado", Reason = "Apertura",
        };
        db.VacationMovements.Add(goce);
        await db.SaveChangesAsync();

        db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = VacationId, MovementId = goce.Id, Bag = VacationMovementBag.Legales,
            Period = "2026-2027", Days = 29m, CreatedAt = _clock.UtcStamp(),
            VinculoLaboralId = Vinculo, EarningPeriodId = "2026-2027",
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = EmployeeId, Period = "2025-2026", BagType = VacationLedgerCategory.Legales,
            EarnedDays = 29.75m, PendingBalance = 29.75m, IsCurrent = true,
            CalculatedAt = _clock.UtcStamp(), Confidence = "Baja",
            VinculoLaboralId = Vinculo, EarningPeriodId = "2025-2026",
        });
        await db.SaveChangesAsync();
        return goce.Id;
    }

    [Fact]
    public async Task Reintento_transitorio_no_duplica_movimientos_ni_asignaciones()
    {
        var goceId = await SeedAsync();
        var interceptor = new ThrowOnceTransient();
        var options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(interceptor)
            .ReplaceService<IExecutionStrategyFactory, FlakyRetryStrategyFactory>()
            .Options;
        var service = new VacationLedgerRegularizationService(new TestFactory(options), _clock);

        var plan = Assert.Single((await service.RunAsync([EmployeeId], apply: true)).Employees);
        Assert.Equal(1, plan.FifoReassignments);
        Assert.True(interceptor.Triggered, "La estrategia no reintentó el fallo transitorio.");

        await using var db = new IbrDbContext(_options);
        Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
            row.PostingKey == $"RegFifo:{goceId}:fix" && row.State == VacationMovementState.Vigente));
        Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
            row.ReversalOfMovementId == goceId && row.State == VacationMovementState.Vigente));
        Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Truncas && row.Days == 7.92m && row.State == VacationMovementState.Vigente));
        Assert.Equal(1, await db.VacationRequestAssignments.CountAsync(row =>
            row.VacationId == VacationId && row.Period == "2025-2026" && row.Days == 29m));
    }

    private sealed class ThrowOnceTransient : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private int _count;
        public bool Triggered { get; private set; }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _count) == 1)
            {
                Triggered = true;
                throw new TransientProbeException();
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class TransientProbeException : Exception;

    private sealed class FlakyRetryStrategyFactory(
        Microsoft.EntityFrameworkCore.Storage.ExecutionStrategyDependencies dependencies)
        : IExecutionStrategyFactory
    {
        public IExecutionStrategy Create() => new FlakyRetryStrategy(dependencies);
    }

    private sealed class FlakyRetryStrategy(
        Microsoft.EntityFrameworkCore.Storage.ExecutionStrategyDependencies dependencies)
        : Microsoft.EntityFrameworkCore.Storage.ExecutionStrategy(
            dependencies, maxRetryCount: 1, maxRetryDelay: TimeSpan.FromSeconds(1))
    {
        public override bool RetriesOnFailure => true;
        protected override bool ShouldRetryOn(Exception exception) => exception is TransientProbeException;
        protected override TimeSpan? GetNextDelay(Exception lastException) => TimeSpan.FromMilliseconds(5);
    }

    private sealed class ThrowOnNthSaveChanges(int n) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private int _count;
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _count) == n)
                throw new InvalidOperationException("Fallo simulado en la actualización/reproyección.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class TestFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
