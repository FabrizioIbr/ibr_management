using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Invariantes del libro de movimientos: el saldo sale de sumar asientos vigentes; traspaso y
/// vencimiento no cambian el total; la compensación solo existe en Legales; una solicitud tiene
/// un único Goce. Incluye la reproducción de los casos Erick (30 y 25) y Minaya (29).
/// </summary>
public sealed class VacationMovementServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 15, 0, 0, TimeSpan.Zero);

    private const int ErickId = 1;
    private const int MinayaId = 2;
    private const int RequestId = 100;

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private VacationMovementService _service = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(_options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        _db.Employees.AddRange(
            new Employee
            {
                EmployeeId = ErickId,
                CompanyId = 2,
                FullName = "Erick Escalante Villarreal",
                Email = "erick.escalante@example.test",
                DocumentType = "DNI",
                DocumentNumber = "07698513"
            },
            new Employee
            {
                EmployeeId = MinayaId,
                CompanyId = 2,
                FullName = "Minaya",
                Email = "minaya@example.test",
                DocumentType = "DNI",
                DocumentNumber = "12345678"
            });
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = RequestId,
            EmployeeId = ErickId,
            StartDate = new DateOnly(2026, 1, 5),
            EndDate = new DateOnly(2026, 1, 9),
            CalendarDays = 5m,
            WorkingDays = 5m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _service = new VacationMovementService(
            new TestDbContextFactory(_options), new AllowAllWriteGuard(), new FixedClock(Now));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Traspaso_deja_el_total_constante_y_dos_filas_con_la_misma_referencia()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            ErickId, 10m, VacationMovementBag.Legales, "2025-2026", D(2026, 1, 1)));

        var before = await _service.GetBalanceAsync(ErickId);

        var pair = await _service.RegistrarTraspasoAsync(new VacationTransferInput(
            ErickId,
            VacationMovementBag.Legales,
            VacationMovementBag.LegalesVencidas,
            "2025-2026",
            "2025-2026",
            4m,
            D(2026, 6, 1),
            VacationMovementReference.Traspaso,
            900));

        var after = await _service.GetBalanceAsync(ErickId);

        Assert.Equal(before.Total, after.Total);
        Assert.Equal(-4m, pair.Origin.Days);
        Assert.Equal(4m, pair.Destination.Days);
        Assert.Equal(pair.Origin.ReferenceId, pair.Destination.ReferenceId);

        var rows = await _db.VacationMovements.AsNoTracking()
            .Where(movement => movement.ReferenceId == 900)
            .ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(0m, rows.Sum(movement => movement.Days));
    }

    [Fact]
    public async Task Vencimiento_mueve_dias_de_Legales_a_Vencidas_sin_cambiar_el_total()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            ErickId, 12m, VacationMovementBag.Legales, "2025-2026", D(2026, 1, 1)));

        var before = await _service.GetBalanceAsync(ErickId);

        var pair = await _service.RegistrarVencimientoAsync(new VacationExpirationInput(
            ErickId, "2025-2026", "2025-2026", 5m, D(2026, 4, 30), 901));

        var after = await _service.GetBalanceAsync(ErickId);

        Assert.Equal(before.Total, after.Total);
        Assert.Equal(VacationMovementBag.Legales, pair.Origin.Bag);
        Assert.Equal(VacationMovementBag.LegalesVencidas, pair.Destination.Bag);
        Assert.Equal(-5m, pair.Origin.Days);
        Assert.Equal(5m, pair.Destination.Days);
        Assert.Equal(pair.Origin.ReferenceId, pair.Destination.ReferenceId);

        Assert.Equal(7m, after.Lines.Single(line => line.Bag == VacationMovementBag.Legales).Days);
        Assert.Equal(5m, after.Lines.Single(line => line.Bag == VacationMovementBag.LegalesVencidas).Days);
    }

    [Fact]
    public async Task Compensacion_sobre_Legales_Vencidas_reduce_el_saldo_de_esa_bolsa()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            ErickId, 8m, VacationMovementBag.LegalesVencidas, "2025-2026", D(2026, 1, 1),
            VinculoLaboralId: "V", EarningPeriodId: "2025-2026", PostingKey: "Dev:venc:1"));

        var movement = await _service.RegistrarCompensacionAsync(new VacationCompensationInput(
            ErickId, 5m, VacationMovementBag.LegalesVencidas, D(2026, 6, 1), "2025-2026",
            VinculoLaboralId: "V", EarningPeriodId: "2025-2026", PostingKey: "Comp:venc:1"));

        Assert.Equal(VacationMovementBag.LegalesVencidas, movement.Bag);
        Assert.Equal(-5m, movement.Days);

        _db.ChangeTracker.Clear();
        Assert.Equal(-5m, await _db.VacationMovements
            .Where(row => row.EmployeeId == ErickId
                          && row.Type == VacationMovementType.Compensacion
                          && row.Bag == VacationMovementBag.LegalesVencidas)
            .SumAsync(row => row.Days));
    }

    [Fact]
    public async Task Goce_duplicado_de_una_solicitud_se_rechaza()
    {
        await _service.RegistrarGoceAsync(new VacationGoceInput(
            ErickId, RequestId, 5m, D(2026, 1, 5), "2025-2026"));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarGoceAsync(new VacationGoceInput(
                ErickId, RequestId, 5m, D(2026, 1, 5), "2025-2026")));

        Assert.Contains("Goce", exception.Message);
        Assert.Equal(1, await _db.VacationMovements.CountAsync(
            movement => movement.Type == VacationMovementType.Goce));
    }

    [Fact]
    public async Task Reproduce_Erick_30_y_25()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            ErickId, 30m, VacationMovementBag.Legales, "2025-2026", D(2026, 1, 1)));
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            ErickId, 25m, VacationMovementBag.LegalesVencidas, "2024-2025", D(2025, 1, 1)));

        var balance = await _service.GetBalanceAsync(ErickId);

        Assert.Equal(55m, balance.Total);
        Assert.Equal(30m, balance.Lines.Single(line => line.Bag == VacationMovementBag.Legales).Days);
        Assert.Equal(25m, balance.Lines.Single(line => line.Bag == VacationMovementBag.LegalesVencidas).Days);
    }

    [Fact]
    public async Task Reproduce_Minaya_29()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            MinayaId, 29m, VacationMovementBag.Legales, "2025-2026", D(2026, 1, 1)));

        var balance = await _service.GetBalanceAsync(MinayaId);

        Assert.Equal(29m, balance.Total);
        Assert.Equal(29m, balance.Lines.Single(line => line.Bag == VacationMovementBag.Legales).Days);
    }

    [Fact]
    public async Task Anular_no_borra_y_saca_el_asiento_del_saldo()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            ErickId, 10m, VacationMovementBag.Legales, "2025-2026", D(2026, 1, 1)));
        var goce = await _service.RegistrarGoceAsync(new VacationGoceInput(
            ErickId, RequestId, 4m, D(2026, 1, 5), "2025-2026"));

        Assert.Equal(6m, (await _service.GetBalanceAsync(ErickId)).Total);

        var anulado = await _service.AnularAsync(goce.MovementId, new VacationVoidInput("Error de carga", "tester"));

        Assert.Equal(VacationMovementState.Anulado, anulado.State);
        var row = await _db.VacationMovements.AsNoTracking()
            .SingleAsync(movement => movement.Id == goce.MovementId);
        Assert.Equal(VacationMovementState.Anulado, row.State);
        Assert.NotNull(row.VoidedAt);
        Assert.Equal("Error de carga", row.VoidReason);
        Assert.Equal(10m, (await _service.GetBalanceAsync(ErickId)).Total);
    }

    [Fact]
    public async Task Escritura_bajo_suplantacion_se_deniega()
    {
        var denied = new VacationMovementService(
            new TestDbContextFactory(_options), new DenyWriteGuard(), new FixedClock(Now));

        await Assert.ThrowsAsync<ImpersonationWriteDeniedException>(() =>
            denied.RegistrarDevengoAsync(new VacationAccrualInput(
                ErickId, 10m, VacationMovementBag.Legales, "2025-2026", D(2026, 1, 1))));

        Assert.Equal(0, await _db.VacationMovements.CountAsync());
    }

    [Fact]
    public async Task Aceptar_sugerencia_crea_goce_y_asignacion()
    {
        var movement = await _service.AceptarSugerenciaAsync(new VacationSuggestionAcceptInput(
            ErickId,
            RequestId,
            D(2026, 1, 5),
            "tester",
            [new VacationSuggestionAllocationInput(VacationMovementBag.Legales, "2025-2026", 5m)]));

        Assert.Equal(-5m, movement.Days);
        Assert.Equal(VacationMovementReference.Solicitud, movement.ReferenceType);
        var assignments = await _db.VacationRequestAssignments.AsNoTracking()
            .Where(assignment => assignment.MovementId == movement.MovementId)
            .ToListAsync();
        Assert.Single(assignments);
        Assert.Equal(5m, assignments[0].Days);
    }

    [Fact]
    public async Task Aceptar_sugerencia_con_suma_distinta_se_rechaza()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.AceptarSugerenciaAsync(new VacationSuggestionAcceptInput(
                ErickId,
                RequestId,
                D(2026, 1, 5),
                "tester",
                [new VacationSuggestionAllocationInput(VacationMovementBag.Legales, "2025-2026", 3m)])));

        Assert.Equal(0, await _db.VacationMovements.CountAsync());
    }

    [Fact]
    public async Task Reasignacion_anula_el_goce_y_crea_uno_nuevo_enlazado()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            ErickId, 10m, VacationMovementBag.Legales, "2025-2026", D(2026, 1, 1)));
        var goce = await _service.RegistrarGoceAsync(new VacationGoceInput(
            ErickId, RequestId, 5m, D(2026, 1, 5), "2025-2026", VacationMovementBag.Legales));
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            ErickId, 5m, VacationMovementBag.LegalesVencidas, "2024-2025", D(2025, 1, 1)));

        var replacement = await _service.ReasignarGoceAsync(RequestId, new VacationReassignmentInput(
            "Corregir bolsa",
            "tester",
            D(2026, 2, 1),
            [new VacationReassignmentAllocationInput(VacationMovementBag.LegalesVencidas, "2024-2025", 5m)]));

        var previous = await _db.VacationMovements.AsNoTracking()
            .SingleAsync(movement => movement.Id == goce.MovementId);
        var created = await _db.VacationMovements.AsNoTracking()
            .SingleAsync(movement => movement.Id == replacement.MovementId);

        Assert.Equal(VacationMovementState.Anulado, previous.State);
        Assert.Equal(goce.MovementId, created.PreviousMovementId);
        Assert.Equal(-5m, created.Days);
        Assert.Equal(VacationMovementBag.LegalesVencidas, created.Bag);
        Assert.Equal(1, await _db.VacationRequestAssignments
            .CountAsync(assignment => assignment.MovementId == replacement.MovementId));
    }

    [Fact]
    public async Task Reasignacion_con_fallo_a_mitad_deja_el_goce_anterior_vigente()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            ErickId, 10m, VacationMovementBag.Legales, "2025-2026", D(2026, 1, 1)));
        var goce = await _service.RegistrarGoceAsync(new VacationGoceInput(
            ErickId, RequestId, 5m, D(2026, 1, 5), "2025-2026", VacationMovementBag.Legales));

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            _service.ReasignarGoceAsync(RequestId, new VacationReassignmentInput(
                "Detalle duplicado",
                "tester",
                D(2026, 2, 1),
                [
                    new VacationReassignmentAllocationInput(VacationMovementBag.Legales, "2025-2026", 3m),
                    new VacationReassignmentAllocationInput(VacationMovementBag.Legales, "2025-2026", 3m),
                ])));

        var still = await _db.VacationMovements.AsNoTracking()
            .SingleAsync(movement => movement.Id == goce.MovementId);
        Assert.Equal(VacationMovementState.Vigente, still.State);
        Assert.Equal(0, await _db.VacationMovements
            .CountAsync(movement => movement.PreviousMovementId != null));
    }

    [Fact]
    public async Task Apertura_crea_ajustes_por_periodo_y_bolsa_con_la_fecha_de_corte()
    {
        var rows = await _service.RegistrarAperturaAsync(new VacationOpeningInput(
            ErickId,
            D(2026, 1, 1),
            "Apertura histórica entregada por RRHH",
            "tester",
            [
                new VacationOpeningLineInput(VacationMovementBag.Legales, "2025-2026", 30m),
                new VacationOpeningLineInput(VacationMovementBag.LegalesVencidas, "2024-2025", 5m, EsAcumulada: true),
            ]));

        Assert.Equal(2, rows.Count);

        var persisted = await _db.VacationMovements.AsNoTracking()
            .Where(movement => movement.ReferenceType == VacationMovementReference.Apertura)
            .ToListAsync();

        Assert.Equal(2, persisted.Count);
        Assert.All(persisted, movement =>
        {
            Assert.Equal(VacationMovementType.Ajuste, movement.Type);
            Assert.Equal(D(2026, 1, 1), movement.Date);
            Assert.Equal(VacationMovementState.Vigente, movement.State);
        });
        Assert.Contains(persisted, movement => movement.Bag == VacationMovementBag.LegalesVencidas
                                               && movement.EsAcumulada);
    }

    [Fact]
    public async Task Confirmar_borrador_crea_el_goce_y_limpia_el_borrador()
    {
        _db.VacationAssignmentDrafts.Add(new VacationAssignmentDraft
        {
            EmployeeId = ErickId,
            VacationId = RequestId,
            Period = "2026-2027",
            Bag = VacationMovementBag.Adelantada,
            Days = 5m,
            Author = "tester",
            CreatedAt = Now.UtcDateTime,
            UpdatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var created = await _service.ConfirmarBorradorAsync(ErickId, "tester@example.test");

        var movement = Assert.Single(created);
        Assert.Equal(VacationMovementType.Goce, movement.Type);
        Assert.Equal(VacationMovementBag.Adelantada, movement.Bag);
        Assert.Equal("2026-2027", movement.Period);
        Assert.Equal(-5m, movement.Days);
        Assert.Equal(RequestId, movement.ReferenceId);

        var assignment = Assert.Single(await _db.VacationRequestAssignments
            .Where(item => item.VacationId == RequestId)
            .ToListAsync());
        Assert.Equal(VacationMovementBag.Adelantada, assignment.Bag);
        Assert.Equal("2026-2027", assignment.Period);
        Assert.Equal(5m, assignment.Days);

        Assert.Equal(0, await _db.VacationAssignmentDrafts.CountAsync(
            draft => draft.EmployeeId == ErickId));
    }

    [Fact]
    public async Task Apertura_duplicada_se_rechaza()
    {
        var input = new VacationOpeningInput(
            ErickId,
            D(2026, 1, 1),
            "Apertura",
            "tester",
            [new VacationOpeningLineInput(VacationMovementBag.Legales, "2025-2026", 30m)]);

        await _service.RegistrarAperturaAsync(input);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarAperturaAsync(input));

        Assert.Equal(1, await _db.VacationMovements.CountAsync(
            movement => movement.ReferenceType == VacationMovementReference.Apertura));
    }

    [Fact]
    public async Task Apertura_bajo_suplantacion_se_deniega()
    {
        var denied = new VacationMovementService(
            new TestDbContextFactory(_options), new DenyWriteGuard(), new FixedClock(Now));

        await Assert.ThrowsAsync<ImpersonationWriteDeniedException>(() =>
            denied.RegistrarAperturaAsync(new VacationOpeningInput(
                ErickId,
                D(2026, 1, 1),
                "Apertura",
                "tester",
                [new VacationOpeningLineInput(VacationMovementBag.Legales, "2025-2026", 30m)])));
    }

    [Fact]
    public async Task Reverso_de_revision_heredada_por_confianza_Baja_no_se_bloquea()
    {
        var movement = new VacationMovement
        {
            EmployeeId = ErickId, Type = VacationMovementType.Goce, Bag = VacationMovementBag.Legales,
            Period = "2025-2026", EarningPeriodId = "2025-2026", Date = D(2026, 1, 5), Days = -2m,
            ReferenceType = VacationMovementReference.Apertura, State = VacationMovementState.Vigente,
            CreatedBy = "test", CreatedAt = Now.UtcDateTime,
            SourceSystem = VacationMovementSource.Opening,
            Confidence = VacationOpeningReviewPolicy.LowConfidence,
            ReviewState = VacationOpeningReviewPolicy.ReviewState,
            PostingKey = "Opening:test:goce:1",
        };
        _db.VacationMovements.Add(movement);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var reversal = await _service.RegistrarReversoAsync(new VacationReversalInput(
            movement.Id, "Reverso de prueba", "tester", D(2026, 6, 1), "Rev:test:1"));

        Assert.Equal(2m, reversal.Days);
        Assert.Equal(movement.Id, reversal.ReversalOfMovementId);
    }

    [Fact]
    public async Task Reverso_de_revision_concreta_si_se_bloquea()
    {
        var movement = new VacationMovement
        {
            EmployeeId = ErickId, Type = VacationMovementType.Goce, Bag = VacationMovementBag.Legales,
            Period = "2025-2026", EarningPeriodId = "2025-2026", Date = D(2026, 1, 5), Days = -2m,
            ReferenceType = VacationMovementReference.Apertura, State = VacationMovementState.Vigente,
            CreatedBy = "test", CreatedAt = Now.UtcDateTime,
            SourceSystem = VacationMovementSource.Ibr,
            ReviewState = VacationOpeningReviewPolicy.ReviewState,
            PostingKey = "Opening:test:goce:2",
        };
        _db.VacationMovements.Add(movement);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.RegistrarReversoAsync(
            new VacationReversalInput(movement.Id, "Reverso de prueba", "tester", D(2026, 6, 1), "Rev:test:2")));
    }

    private static DateOnly D(int year, int month, int day) => new(year, month, day);
}
