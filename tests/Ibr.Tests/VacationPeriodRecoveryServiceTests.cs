using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Recuperación controlada de un período parcialmente reconocido: neutraliza una reducción Buk de
/// truncas previa al consolidado y completa el cierre con el residual correcto.
/// </summary>
public sealed class VacationPeriodRecoveryServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
    private static readonly FixedClock Clock = new(Now);

    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private TestDbContextFactory _factory = null!;
    private VacationMovementService _movementService = null!;
    private VacationPeriodRecoveryService _recovery = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;

        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        await db.SaveChangesAsync();

        _factory = new TestDbContextFactory(_options);
        _movementService = new VacationMovementService(_factory, new AllowAllWriteGuard(), Clock);
        _recovery = new VacationPeriodRecoveryService(_factory, _movementService, Clock);
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Persiste_solo_la_evidencia_consolidada_sin_disparar_cierre()
    {
        await using (var db = new IbrDbContext(_options))
        {
            db.Employees.Add(new Employee
            {
                EmployeeId = 13553,
                CompanyId = 2,
                FullName = "Gabriel",
                Email = "gabriel@example.test",
                Status = "activo",
                HireDate = new DateOnly(2022, 12, 5),
            });
            await db.SaveChangesAsync();
        }

        var first = await _recovery.PersistConsolidatedEvidenceAsync(new VacationConsolidatedEvidenceInput(
            EmployeeId: 13553,
            VacationDefinitionId: 8,
            PeriodStartDate: new DateOnly(2025, 12, 4),
            EarnedDays: 30m,
            EarnedAt: new DateOnly(2026, 12, 4),
            ExpirationDate: new DateOnly(2027, 12, 4)));

        Assert.Equal(VacationConsolidatedEvidenceStatus.Inserted, first.Status);
        await using (var db = new IbrDbContext(_options))
        {
            var rows = await db.PeriodosApiBuk.Where(row => row.EmployeeId == 13553).ToListAsync();
            var row = Assert.Single(rows);
            Assert.Equal(30m, row.EarnedDays);
            Assert.False(row.IsProportional);
            Assert.False(row.Compensated);
            Assert.Empty(await db.VacationClosures.Where(row => row.EmployeeId == 13553).ToListAsync());
        }

        var second = await _recovery.PersistConsolidatedEvidenceAsync(new VacationConsolidatedEvidenceInput(
            EmployeeId: 13553,
            VacationDefinitionId: 8,
            PeriodStartDate: new DateOnly(2025, 12, 4),
            EarnedDays: 30m,
            EarnedAt: new DateOnly(2026, 12, 4),
            ExpirationDate: new DateOnly(2027, 12, 4)));
        Assert.Equal(VacationConsolidatedEvidenceStatus.AlreadyPresent, second.Status);
    }

    [Fact]
    public async Task Recupera_Gabriel_neutralizando_la_trunca_y_reconociendo_solo_el_residual()
    {
        await SeedGabrielAsync();

        var diagnostic = await _recovery.DiagnoseAsync(13553, "2025-2026");
        Assert.Equal(VacationPeriodRecoveryStatus.Recoverable, diagnostic.Status);
        Assert.Equal(30m, diagnostic.TargetRight);
        Assert.Equal(29.67m, diagnostic.ApertureRights);
        Assert.Equal(0.33m, diagnostic.ResidualToRecognize);
        Assert.Equal(16868, diagnostic.AnomalousMovementId);

        var result = await _recovery.ApplyAsync(13553, "2025-2026", 16868, "Remuneraciones");
        Assert.Equal(VacationPeriodRecoveryStatus.Applied, result.Status);
        Assert.NotNull(result.ReversalMovementId);
        Assert.NotNull(result.ClosureId);

        await using var db = new IbrDbContext(_options);
        // El movimiento original se conserva y queda neutralizado por un reverso vigente.
        var original = await db.VacationMovements.SingleAsync(movement => movement.Id == 16868);
        Assert.Equal(-29.67m, original.Days);
        var reversal = await db.VacationMovements.SingleAsync(movement =>
            movement.ReversalOfMovementId == 16868 && movement.State == VacationMovementState.Vigente);
        Assert.Equal(29.67m, reversal.Days);
        Assert.Equal(VacationMovementBag.Truncas, reversal.Bag);

        // El cierre reconoce el complemento de 0.33, no un segundo devengo de 30.
        var closure = await db.VacationClosures.SingleAsync(row =>
            row.EmployeeId == 13553 && row.Period == "2025-2026");
        Assert.Equal(30m, closure.EarnedDays);
        Assert.Equal(1m, closure.TakenDays);
        Assert.Equal(29m, closure.ClosingBalance);
        var closingDevengo = await db.VacationMovements.SingleAsync(movement =>
            movement.ReferenceType == VacationMovementReference.Cierre
            && movement.ReferenceId == closure.Id
            && movement.Type == VacationMovementType.Devengo);
        Assert.Equal(0.33m, closingDevengo.Days);
        Assert.Equal(VacationMovementBag.Legales, closingDevengo.Bag);

        // No se inventan reclasificaciones Truncas→Legales para este caso.
        Assert.False(await db.VacationMovements.AnyAsync(movement =>
            movement.ReferenceType == VacationMovementReference.Cierre
            && movement.ReferenceId == closure.Id
            && movement.Type == VacationMovementType.Traspaso));

        // Las asignaciones definitivas se conservan.
        var assignments = await db.VacationRequestAssignments
            .Where(row => row.VacationId == 33890)
            .OrderBy(row => row.Id)
            .ToListAsync();
        Assert.Equal(2, assignments.Count);
        Assert.Equal(10m, assignments[0].Days);
        Assert.Equal("2024-2025", assignments[0].Period);
        Assert.Equal(1m, assignments[1].Days);
        Assert.Equal("2025-2026", assignments[1].Period);

        // La trunca del nuevo período se conserva.
        Assert.Equal(0.17m, await db.VacationMovements
            .Where(movement => movement.EmployeeId == 13553
                               && movement.Period == "2026-2027"
                               && movement.Bag == VacationMovementBag.Truncas
                               && movement.State == VacationMovementState.Vigente)
            .SumAsync(movement => movement.Days));

        var pending = await db.LedgerFinales
            .Where(row => row.EmployeeId == 13553 && row.IsCurrent)
            .SumAsync(row => row.PendingBalance);
        Assert.Equal(29.17m, pending);

        var closedLedger = await db.LedgerFinales.SingleAsync(row =>
            row.EmployeeId == 13553
            && row.Period == "2025-2026"
            && row.BagType == VacationLedgerCategory.Legales
            && row.IsCurrent);
        Assert.Equal(30m, closedLedger.EarnedDays);
        Assert.Equal(1m, closedLedger.TakenDays);
        Assert.Equal(0m, closedLedger.TruncatedDays);
        Assert.Equal(29m, closedLedger.PendingBalance);
    }

    [Fact]
    public async Task Una_segunda_ejecucion_es_idempotente_y_no_duplica_reverso_ni_cierre()
    {
        await SeedGabrielAsync();
        await _recovery.ApplyAsync(13553, "2025-2026", 16868, "Remuneraciones");

        var second = await _recovery.ApplyAsync(13553, "2025-2026", 16868, "Remuneraciones");

        Assert.Equal(VacationPeriodRecoveryStatus.AlreadyComplete, second.Status);
        await using var db = new IbrDbContext(_options);
        Assert.Equal(1, await db.VacationMovements.CountAsync(movement => movement.ReversalOfMovementId == 16868));
        Assert.Equal(1, await db.VacationClosures.CountAsync(row => row.EmployeeId == 13553 && row.Period == "2025-2026"));
        Assert.Equal(1, await db.VacationMovements.CountAsync(movement =>
            movement.EmployeeId == 13553
            && movement.ReferenceType == VacationMovementReference.Cierre
            && movement.Type == VacationMovementType.Devengo));
    }

    [Fact]
    public async Task No_repara_una_trunca_negativa_sin_evidencia_consolidada()
    {
        await SeedGabrielAsync(includeConsolidated: false);

        var diagnostic = await _recovery.DiagnoseAsync(13553, "2025-2026");

        Assert.Equal(VacationPeriodRecoveryStatus.InsufficientEvidence, diagnostic.Status);
        var result = await _recovery.ApplyAsync(13553, "2025-2026", 16868, "Remuneraciones");
        Assert.Equal(VacationPeriodRecoveryStatus.InsufficientEvidence, result.Status);

        await using var db = new IbrDbContext(_options);
        Assert.False(await db.VacationMovements.AnyAsync(movement => movement.ReversalOfMovementId == 16868));
        Assert.False(await db.VacationClosures.AnyAsync(row => row.EmployeeId == 13553 && row.Period == "2025-2026"));
    }

    [Fact]
    public async Task Permite_una_correccion_legitima_a_cero_sin_truncas_de_apertura()
    {
        const int employeeId = 20900;
        var hireDate = new DateOnly(2024, 1, 1);
        await using (var db = new IbrDbContext(_options))
        {
            db.Employees.Add(new Employee
            {
                EmployeeId = employeeId,
                CompanyId = 2,
                FullName = "Corrección Legítima",
                Email = "correccion@example.test",
                Status = "activo",
                HireDate = hireDate,
            });
            db.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Truncas,
                Bag = VacationMovementBag.Truncas,
                Period = "2026-2027",
                EarningPeriodId = "2026-2027",
                VinculoLaboralId = CesesClaves.VinculoLaboralId(employeeId, hireDate),
                Date = new DateOnly(2026, 10, 1),
                Days = 1.5m,
                ReferenceType = VacationMovementReference.Manual,
                SourceSystem = VacationMovementSource.Buk,
                State = VacationMovementState.Vigente,
                CreatedBy = "tester",
                CreatedAt = Now.UtcDateTime,
            });
            await db.SaveChangesAsync();
        }

        await using var db2 = new IbrDbContext(_options);
        var result = await VacationBukTruncasPosting.ApplyAsync(
            db2,
            _movementService,
            employeeId,
            [
                new BukEarnedVacation
                {
                    VacationDefinitionId = 8,
                    PeriodStartDate = "2026-01-01",
                    EarnedDays = 0m,
                    Proportional = true,
                },
            ],
            new DateOnly(2026, 12, 6));

        Assert.True(result.Posted);
        Assert.Equal(-1.5m, result.Delta);
        Assert.False(result.RequiresReview);
    }

    [Fact]
    public async Task Protege_la_reduccion_a_cero_y_la_deriva_a_revision_si_hay_truncas_de_apertura()
    {
        const int employeeId = 20901;
        var hireDate = new DateOnly(2024, 1, 1);
        await using (var db = new IbrDbContext(_options))
        {
            db.Employees.Add(new Employee
            {
                EmployeeId = employeeId,
                CompanyId = 2,
                FullName = "Transición de Aniversario",
                Email = "transicion@example.test",
                Status = "activo",
                HireDate = hireDate,
            });
            db.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = employeeId,
                Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.Truncas,
                Period = "2026-2027",
                EarningPeriodId = "2026-2027",
                VinculoLaboralId = CesesClaves.VinculoLaboralId(employeeId, hireDate),
                Date = new DateOnly(2026, 1, 1),
                Days = 29.67m,
                ReferenceType = VacationMovementReference.Apertura,
                SourceRecordKey = VacationOpeningComponent.Truncas,
                SourceSystem = VacationMovementSource.Opening,
                State = VacationMovementState.Vigente,
                CreatedBy = "Opening847",
                CreatedAt = Now.UtcDateTime,
            });
            await db.SaveChangesAsync();
        }

        await using var db2 = new IbrDbContext(_options);
        var result = await VacationBukTruncasPosting.ApplyAsync(
            db2,
            _movementService,
            employeeId,
            [
                new BukEarnedVacation
                {
                    VacationDefinitionId = 8,
                    PeriodStartDate = "2026-01-01",
                    EarnedDays = 0m,
                    Proportional = true,
                },
            ],
            new DateOnly(2026, 12, 6));

        Assert.False(result.Posted);
        Assert.True(result.RequiresReview);
        Assert.Contains("protegida", result.ReviewReason);
    }

    [Fact]
    public async Task Cierre_sin_fraccionamiento_contabiliza_el_goce_del_periodo()
    {
        const int employeeId = 20902;
        var hireDate = new DateOnly(2020, 1, 1);
        var vinculo = CesesClaves.VinculoLaboralId(employeeId, hireDate);
        await using (var db = new IbrDbContext(_options))
        {
            db.Employees.Add(new Employee
            {
                EmployeeId = employeeId,
                CompanyId = 2,
                FullName = "Sin Fraccionamiento",
                Email = "sinfraccion@example.test",
                Status = "activo",
                HireDate = hireDate,
            });
            db.VacationMovements.AddRange(
                new VacationMovement
                {
                    EmployeeId = employeeId,
                    Type = VacationMovementType.Ajuste,
                    Bag = VacationMovementBag.Legales,
                    Period = "2025-2026",
                    EarningPeriodId = "2025-2026",
                    VinculoLaboralId = vinculo,
                    Date = new DateOnly(2025, 1, 1),
                    Days = 30m,
                    ReferenceType = VacationMovementReference.Apertura,
                    SourceRecordKey = VacationOpeningComponent.Derechos,
                    State = VacationMovementState.Vigente,
                    CreatedBy = "Opening847",
                    CreatedAt = Now.UtcDateTime,
                },
                new VacationMovement
                {
                    EmployeeId = employeeId,
                    Type = VacationMovementType.Goce,
                    Bag = VacationMovementBag.Legales,
                    Period = "2025-2026",
                    EarningPeriodId = "2025-2026",
                    VinculoLaboralId = vinculo,
                    Date = new DateOnly(2026, 6, 1),
                    Days = -4m,
                    ReferenceType = VacationMovementReference.Solicitud,
                    State = VacationMovementState.Vigente,
                    CreatedBy = "tester",
                    CreatedAt = Now.UtcDateTime,
                });
            await db.SaveChangesAsync();
        }

        await _movementService.RegistrarCierrePeriodoAsync(new VacationEarningCloseCommand(
            employeeId, vinculo, "2025-2026", "2025-2026", TargetRight: 30m,
            RecognizedRights: 0m, ConsumedDays: 0m, ClosureDate: new DateOnly(2026, 12, 6),
            Actor: "tester"));

        await using var verify = new IbrDbContext(_options);
        var closure = await verify.VacationClosures.SingleAsync(row =>
            row.EmployeeId == employeeId && row.Period == "2025-2026");
        Assert.Equal(4m, closure.TakenDays);
        Assert.Equal(26m, closure.ClosingBalance);
    }

    private async Task SeedGabrielAsync(bool includeConsolidated = true)
    {
        const int employeeId = 13553;
        const string vinculo = "BUK:13553:2022-12-05";
        await using var db = new IbrDbContext(_options);
        db.Employees.Add(new Employee
        {
            EmployeeId = employeeId,
            CompanyId = 2,
            FullName = "Gabriel",
            Email = "gabriel@example.test",
            Status = "activo",
            HireDate = new DateOnly(2022, 12, 5),
            DiasVacacionesAnuales = 30m,
        });
        db.VacationDefinitions.Add(new VacationDefinition
        {
            DefinitionId = 8,
            Code = "general",
            Name = "General",
            VacationTypeCode = "legales",
            VacationTypeName = "Legales",
        });
        if (includeConsolidated)
        {
            db.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2025, 12, 4),
                EarnedDays = 30m,
                IsProportional = false,
                Compensated = false,
                EarnedAt = new DateOnly(2026, 12, 4),
                SyncedAt = Now.UtcDateTime,
            });
        }

        db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 33890,
            EmployeeId = employeeId,
            StartDate = new DateOnly(2026, 11, 9),
            EndDate = new DateOnly(2026, 11, 19),
            CalendarDays = 11m,
            WorkingDays = 11m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime,
        });

        db.VacationMovements.AddRange(
            new VacationMovement
            {
                Id = 14805,
                EmployeeId = employeeId,
                Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales,
                Period = "2025-2026",
                EarningPeriodId = "2025-2026",
                VinculoLaboralId = vinculo,
                Date = new DateOnly(2025, 12, 5),
                Days = 29.67m,
                ReferenceType = VacationMovementReference.Apertura,
                SourceRecordKey = VacationOpeningComponent.Truncas,
                SourceSystem = VacationMovementSource.Opening,
                OpeningRunId = 847,
                State = VacationMovementState.Vigente,
                CreatedBy = "Opening847",
                CreatedAt = Now.UtcDateTime,
            },
            new VacationMovement
            {
                Id = 16868,
                EmployeeId = employeeId,
                Type = VacationMovementType.Truncas,
                Bag = VacationMovementBag.Truncas,
                Period = "2025-2026",
                EarningPeriodId = "2025-2026",
                VinculoLaboralId = vinculo,
                Date = new DateOnly(2026, 12, 4),
                Days = -29.67m,
                ReferenceType = VacationMovementReference.Manual,
                SourceRecordKey = "BukTruncas:2025-2026:0",
                SourceSystem = VacationMovementSource.Buk,
                State = VacationMovementState.Vigente,
                CreatedBy = "Sincronización Buk",
                CreatedAt = Now.UtcDateTime,
            },
            new VacationMovement
            {
                Id = 16310,
                EmployeeId = employeeId,
                Type = VacationMovementType.Goce,
                Bag = null,
                Period = null,
                EarningPeriodId = null,
                VinculoLaboralId = vinculo,
                Date = new DateOnly(2026, 11, 9),
                Days = -11m,
                ReferenceType = VacationMovementReference.Solicitud,
                ReferenceId = 33890,
                State = VacationMovementState.Vigente,
                CreatedBy = "Buk",
                CreatedAt = Now.UtcDateTime,
            },
            new VacationMovement
            {
                Id = 14790,
                EmployeeId = employeeId,
                Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales,
                Period = "2024-2025",
                EarningPeriodId = "2024-2025",
                VinculoLaboralId = vinculo,
                Date = new DateOnly(2024, 12, 5),
                Days = 10m,
                ReferenceType = VacationMovementReference.Apertura,
                SourceRecordKey = VacationOpeningComponent.Derechos,
                SourceSystem = VacationMovementSource.Opening,
                OpeningRunId = 847,
                State = VacationMovementState.Vigente,
                CreatedBy = "Opening847",
                CreatedAt = Now.UtcDateTime,
            },
            new VacationMovement
            {
                Id = 18388,
                EmployeeId = employeeId,
                Type = VacationMovementType.Truncas,
                Bag = VacationMovementBag.Truncas,
                Period = "2026-2027",
                EarningPeriodId = "2026-2027",
                VinculoLaboralId = vinculo,
                Date = new DateOnly(2026, 12, 5),
                Days = 0.17m,
                ReferenceType = VacationMovementReference.Manual,
                SourceRecordKey = "BukTruncas:2026-2027:0.17",
                SourceSystem = VacationMovementSource.Buk,
                State = VacationMovementState.Vigente,
                CreatedBy = "Sincronización Buk",
                CreatedAt = Now.UtcDateTime,
            });

        db.VacationRequestAssignments.AddRange(
            new VacationRequestAssignment
            {
                Id = 88,
                VacationId = 33890,
                MovementId = 16310,
                Bag = VacationMovementBag.Legales,
                Period = "2024-2025",
                EarningPeriodId = "2024-2025",
                VinculoLaboralId = vinculo,
                Days = 10m,
                CreatedAt = Now.UtcDateTime,
            },
            new VacationRequestAssignment
            {
                Id = 89,
                VacationId = 33890,
                MovementId = 16310,
                Bag = VacationMovementBag.Legales,
                Period = "2025-2026",
                EarningPeriodId = "2025-2026",
                VinculoLaboralId = vinculo,
                Days = 1m,
                CreatedAt = Now.UtcDateTime,
            });

        await db.SaveChangesAsync();
    }
}
