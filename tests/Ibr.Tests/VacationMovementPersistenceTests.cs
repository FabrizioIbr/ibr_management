using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationMovementPersistenceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 15, 0, 0, TimeSpan.Zero);
    private const int EmployeeId = 501;
    private const int RequestId = 9001;
    private const string Vinculo = "BUK:501:2026-01-01";
    private const string Period = "2026-2027";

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
        _db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId,
            CompanyId = 2,
            FullName = "Persistencia Ledger",
            Email = "persistencia@example.test",
            DocumentType = "DNI",
            DocumentNumber = "70000001",
            HireDate = new DateOnly(2026, 1, 1),
            Status = "activo",
        });
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = RequestId,
            EmployeeId = EmployeeId,
            StartDate = new DateOnly(2026, 2, 1),
            EndDate = new DateOnly(2026, 2, 6),
            CalendarDays = 6m,
            WorkingDays = 6m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime,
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
    public async Task Devengo_con_PostingKey_es_idempotente_y_guarda_trazabilidad()
    {
        var input = new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Accrual:501:EP-2026:v1");

        var first = await _service.RegistrarDevengoAsync(input);
        var second = await _service.RegistrarDevengoAsync(input);

        Assert.Equal(first.MovementId, second.MovementId);
        Assert.Equal(1, await _db.VacationMovements.CountAsync());

        var row = await _db.VacationMovements.AsNoTracking().SingleAsync();
        Assert.Equal(Vinculo, row.VinculoLaboralId);
        Assert.Equal("EP-2026", row.EarningPeriodId);
        Assert.Equal("Accrual:501:EP-2026:v1", row.PostingKey);
        Assert.Equal(VacationMovementSource.Ibr, row.SourceSystem);
    }

    [Fact]
    public async Task Reverso_exacto_es_unico_y_neutraliza_el_original()
    {
        var devengo = await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Accrual:rev:1"));

        var reversalInput = new VacationReversalInput(
            devengo.MovementId, "Error de carga", "tester", D(2026, 2, 1), "Reversal:rev:1");

        var reversal = await _service.RegistrarReversoAsync(reversalInput);
        var replay = await _service.RegistrarReversoAsync(reversalInput);

        Assert.Equal(reversal.MovementId, replay.MovementId);
        Assert.Equal(-10m, reversal.Days);

        var rows = await _db.VacationMovements.AsNoTracking().ToListAsync();
        Assert.Equal(2, rows.Count);
        var original = Assert.Single(rows, row => row.Id == devengo.MovementId);
        Assert.Equal(VacationMovementState.Vigente, original.State);
        var reversalRow = Assert.Single(rows, row => row.Id == reversal.MovementId);
        Assert.Equal(Vinculo, reversalRow.VinculoLaboralId);
        Assert.Equal(devengo.MovementId, reversalRow.ReversalOfMovementId);
        Assert.Equal(0m, rows.Sum(row => row.Days));
    }

    [Fact]
    public async Task Goce_sin_disponibilidad_suficiente_se_rechaza_por_vinculo()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 5m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Accrual:availability:1"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarGoceAsync(new VacationGoceInput(
                EmployeeId, RequestId, 6m, D(2026, 2, 1), Period, VacationMovementBag.Legales,
                VinculoLaboralId: Vinculo,
                EarningPeriodId: "EP-2026",
                PostingKey: "Goce:availability:1")));

        Assert.Contains("Disponibilidad insuficiente", error.Message);
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row => row.Type == VacationMovementType.Goce));

        await _service.RegistrarGoceAsync(new VacationGoceInput(
            EmployeeId, RequestId, 5m, D(2026, 2, 1), Period, VacationMovementBag.Legales,
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Goce:availability:2"));

        Assert.Equal(1, await _db.VacationMovements.CountAsync(row => row.Type == VacationMovementType.Goce));
    }

    [Fact]
    public async Task Traspaso_idempotente_conserva_el_saldo_global()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            PostingKey: "Accrual:transfer:1"));

        var input = new VacationTransferInput(
            EmployeeId,
            VacationMovementBag.Legales,
            VacationMovementBag.LegalesVencidas,
            Period,
            Period,
            4m,
            D(2026, 6, 1),
            VacationMovementReference.Traspaso,
            77,
            VinculoLaboralId: Vinculo,
            PostingKey: "Transfer:1");

        var first = await _service.RegistrarTraspasoAsync(input);
        var second = await _service.RegistrarTraspasoAsync(input);

        Assert.Equal(first.Origin.MovementId, second.Origin.MovementId);
        Assert.Equal(first.Destination.MovementId, second.Destination.MovementId);
        Assert.Equal(2, await _db.VacationMovements.CountAsync(row => row.Type == VacationMovementType.Traspaso));
        Assert.Equal(10m, (await _service.GetBalanceAsync(EmployeeId)).Total);
    }

    [Fact]
    public async Task Cierre_recalcula_P_y_C_persistidos_e_ignora_valores_desactualizados()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Accrual:close:1"));
        await _service.RegistrarGoceAsync(new VacationGoceInput(
            EmployeeId, RequestId, 4m, D(2026, 2, 1), Period, VacationMovementBag.Legales,
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Goce:close:1"));

        var command = new VacationEarningCloseCommand(
            EmployeeId,
            Vinculo,
            "EP-2026",
            Period,
            TargetRight: 30m,
            RecognizedRights: 999m,
            ConsumedDays: 999m,
            ClosureDate: D(2026, 12, 31),
            Actor: "tester",
            PostingKeyPrefix: "Close:EP-2026");

        var first = await _service.RegistrarCierrePeriodoAsync(command);

        Assert.Single(first);
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Devengo && row.PostingKey!.StartsWith("Close:EP-2026")));
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Traspaso && row.PostingKey!.StartsWith("Close:EP-2026")));

        var closure = await _db.VacationClosures.AsNoTracking().SingleAsync();
        Assert.Equal(30m, closure.EarnedDays);
        Assert.Equal(4m, closure.TakenDays);
        Assert.Equal(10m, closure.RecognizedRights);
        Assert.Equal(26m, closure.ClosingBalance);

        var second = await _service.RegistrarCierrePeriodoAsync(command with
        {
            RuleVersion = "v2",
            PostingKeyPrefix = "Close:EP-2026:other",
        });

        Assert.Equal(first.Select(row => row.MovementId), second.Select(row => row.MovementId));
        Assert.Equal(1, await _db.VacationClosures.CountAsync());

        var balance = await _db.VacationMovements
            .Where(row => row.EmployeeId == EmployeeId && row.State == VacationMovementState.Vigente)
            .SumAsync(row => row.Days);
        Assert.Equal(26m, balance);
    }

    [Fact]
    public async Task Adelanto_reclasifica_asignacion_sin_duplicar_el_goce()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            PostingKey: "Accrual:advance:1"));

        var goce = await _service.RegistrarGoceAsync(new VacationGoceInput(
            EmployeeId, RequestId, 6m, D(2026, 2, 1), Period, VacationMovementBag.Legales,
            VinculoLaboralId: Vinculo,
            PostingKey: "Goce:advance:1"));

        _db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = RequestId,
            MovementId = goce.MovementId,
            Bag = VacationMovementBag.Legales,
            Period = Period,
            Days = 6m,
            CreatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var assignments = await _service.AsignarAdelantoAsync(new VacationAdvanceAssignmentCommand(
            EmployeeId, goce.MovementId, Vinculo, 2m, "2027-2028", D(2026, 12, 31), "tester"));

        var persisted = await _db.VacationRequestAssignments.AsNoTracking()
            .Where(row => row.MovementId == goce.MovementId)
            .ToListAsync();

        Assert.Equal(6m, persisted.Sum(row => row.Days));
        Assert.Single(persisted, row => row.Bag == VacationMovementBag.Adelantada
                                        && row.Period == "2027-2028" && row.Days == 2m);
        Assert.Equal(-6m, (await _db.VacationMovements.AsNoTracking()
            .SingleAsync(row => row.Id == goce.MovementId)).Days);
        Assert.Single(assignments);
    }

    [Fact]
    public async Task Convenio_valida_disponibilidad_y_deja_neto_cero()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            PostingKey: "Accrual:convention:1"));

        var command = new VacationConventionCommand(
            EmployeeId,
            Vinculo,
            Period,
            DocumentedDays: 4m,
            AvailableNonConsumedDays: 6m,
            ExpirationDate: D(2027, 12, 31),
            Date: D(2026, 12, 31),
            Actor: "tester",
            PostingKey: "Convention:1");

        var first = await _service.RegistrarConvenioAsync(command);
        var second = await _service.RegistrarConvenioAsync(command);

        Assert.Equal(first.Origin.MovementId, second.Origin.MovementId);
        Assert.Equal(-4m, first.Origin.Days);
        Assert.Equal(4m, first.Destination.Days);
        Assert.Equal(0m, first.Origin.Days + first.Destination.Days);
        Assert.Equal(10m, (await _service.GetBalanceAsync(EmployeeId)).Total);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarConvenioAsync(command with
            {
                DocumentedDays = 20m,
                AvailableNonConsumedDays = 20m,
                PostingKey = "Convention:2",
            }));
    }

    [Fact]
    public async Task Convenio_no_consume_dias_de_Legales_Vencidas()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.LegalesVencidas, Period, D(2025, 12, 31),
            VinculoLaboralId: Vinculo, EarningPeriodId: Period, PostingKey: "Accrual:expired-only"));

        var command = new VacationConventionCommand(
            EmployeeId, Vinculo, Period, DocumentedDays: 4m, AvailableNonConsumedDays: 6m,
            ExpirationDate: D(2027, 12, 31), Date: D(2026, 12, 31), Actor: "tester",
            PostingKey: "Convention:expired-only");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.RegistrarConvenioAsync(command));
        Assert.DoesNotContain(await _db.VacationMovements.AsNoTracking().ToListAsync(), row =>
            row.PostingKey is "Convention:expired-only:out" or "Convention:expired-only:in");
    }

    [Fact]
    public async Task Un_historico_sin_vinculo_no_financia_un_consumo_nuevo()
    {
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Devengo,
            Bag = VacationMovementBag.Legales,
            Period = Period,
            Date = D(2026, 1, 1),
            Days = 100m,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
            SourceSystem = VacationMovementSource.Historico,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarGoceAsync(new VacationGoceInput(
                EmployeeId, RequestId, 1m, D(2026, 2, 1), Period, VacationMovementBag.Legales,
                VinculoLaboralId: Vinculo,
                PostingKey: "Goce:historical:1")));

        Assert.Contains("Disponibilidad insuficiente", error.Message);
    }

    [Fact]
    public async Task El_cierre_usa_componentes_de_apertura_y_no_el_saldo_neto()
    {
        await _service.RegistrarAperturaAsync(new VacationOpeningInput(
            EmployeeId,
            D(2026, 1, 1),
            "Apertura con evidencia",
            "tester",
            [
                new VacationOpeningLineInput(
                    VacationMovementBag.Legales,
                    Period,
                    Days: 18m,
                    PostingKey: "Opening:components:1",
                    VinculoLaboralId: Vinculo,
                    DerechosGenerados: 30m,
                    TruncasGeneradas: 0m,
                    GoceEfectivo: 10m,
                    Compensaciones: 2m),
            ],
            OpeningRunId: 20));

        var created = await _service.RegistrarCierrePeriodoAsync(new VacationEarningCloseCommand(
            EmployeeId, Vinculo, Period, Period, 30m, 0m, 0m,
            D(2026, 12, 31), "tester", PostingKeyPrefix: "Close:apertura"));

        Assert.Empty(created);
        var closure = await _db.VacationClosures.AsNoTracking().SingleAsync();
        Assert.Equal(30m, closure.EarnedDays);
        Assert.Equal(30m, closure.RecognizedRights);
        Assert.Equal(10m, closure.TakenDays);
        Assert.Equal(2m, closure.CompensatedDays);
        Assert.Equal(18m, closure.ClosingBalance);
    }

    [Fact]
    public async Task El_cierre_bloquea_una_apertura_sin_componentes_de_evidencia()
    {
        await _service.RegistrarAperturaAsync(new VacationOpeningInput(
            EmployeeId,
            D(2026, 1, 1),
            "Apertura neta heredada",
            "tester",
            [
                new VacationOpeningLineInput(
                    VacationMovementBag.Legales, Period, 20m,
                    PostingKey: "Opening:legacy:1",
                    VinculoLaboralId: Vinculo),
            ]));

        var aperture = await _db.VacationMovements.AsNoTracking().SingleAsync();
        Assert.Equal(Period, aperture.EarningPeriodId);
        Assert.Equal(Vinculo, aperture.VinculoLaboralId);
        Assert.Equal("Opening:Neto", aperture.SourceRecordKey);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarCierrePeriodoAsync(new VacationEarningCloseCommand(
                EmployeeId, Vinculo, Period, Period, 30m, 0m, 0m,
                D(2026, 12, 31), "tester")));

        Assert.Contains("no conserva componentes", error.Message);
    }

    [Fact]
    public async Task El_cierre_reclasifica_solo_las_truncas_reconocidas()
    {
        await _service.RegistrarAperturaAsync(new VacationOpeningInput(
            EmployeeId,
            D(2026, 1, 1),
            "Apertura con truncas",
            "tester",
            [
                new VacationOpeningLineInput(
                    VacationMovementBag.Legales,
                    Period,
                    Days: 26m,
                    PostingKey: "Opening:truncas:1",
                    VinculoLaboralId: Vinculo,
                    DerechosGenerados: 20m,
                    TruncasGeneradas: 10m,
                    GoceEfectivo: 4m,
                    Compensaciones: 0m),
            ],
            OpeningRunId: 21));

        var created = await _service.RegistrarCierrePeriodoAsync(new VacationEarningCloseCommand(
            EmployeeId, Vinculo, Period, Period, 30m, 0m, 0m,
            D(2026, 12, 31), "tester", PostingKeyPrefix: "Close:truncas"));

        Assert.Equal(2, created.Count);
        Assert.Equal(0m, created.Sum(row => row.Days));
        Assert.All(created, row => Assert.Equal(VacationMovementType.Traspaso, row.Type));
    }

    [Theory]
    [InlineData(30, 30, 25)]
    [InlineData(29.5833, 29.5833, 24.5833)]
    [InlineData(28.08, 28.08, 23.08)]
    [InlineData(27, 27, 22)]
    public async Task Proyecta_cierre_de_truncas_como_derecho_ordinario(
        decimal targetRight, decimal expectedEarned, decimal expectedBalance)
    {
        await _service.RegistrarAperturaAsync(new VacationOpeningInput(
            EmployeeId, D(2026, 1, 1), "Caso de reproyección", "tester",
            [new VacationOpeningLineInput(
                VacationMovementBag.Legales, Period, 23.08m,
                PostingKey: "Opening:repro:1", VinculoLaboralId: Vinculo,
                DerechosGenerados: 0m, TruncasGeneradas: 28.08m,
                GoceEfectivo: 5m, Compensaciones: 0m)]));

        var command = new VacationEarningCloseCommand(
            EmployeeId, Vinculo, Period, Period, targetRight, 0m, 0m,
            D(2026, 12, 31), "tester", PostingKeyPrefix: "Close:repro");
        var first = await _service.RegistrarCierrePeriodoAsync(command);
        var movementCount = await _db.VacationMovements.CountAsync();
        var second = await _service.RegistrarCierrePeriodoAsync(command);

        var movements = await _db.VacationMovements.AsNoTracking().ToListAsync();
        var row = Assert.Single(VacationLedgerProjector.Build(movements));
        Assert.Equal(VacationLedgerProjector.Build(movements), VacationLedgerProjector.Build(movements));

        Assert.Equal(expectedEarned, row.Ganadas);
        Assert.Equal(0m, row.Truncas);
        Assert.Equal(5m, row.Tomadas);
        Assert.Equal(expectedBalance, row.Saldo);
        Assert.Equal(first.Select(item => item.MovementId), second.Select(item => item.MovementId));
        Assert.Equal(movementCount, await _db.VacationMovements.CountAsync());
        Assert.Single(await _db.VacationClosures.ToListAsync());
        if (targetRight == 27m)
            Assert.Contains(movements, movement => movement.Type == VacationMovementType.Truncas
                                                   && movement.Days == -1.08m
                                                   && movement.PostingKey!.EndsWith("truncas-reduction"));
    }

    [Fact]
    public async Task Sin_evidencia_el_periodo_conserva_truncas_y_consumo()
    {
        await _service.RegistrarAperturaAsync(new VacationOpeningInput(
            EmployeeId, D(2026, 1, 1), "Caso sin evidencia", "tester",
            [new VacationOpeningLineInput(
                VacationMovementBag.Legales, Period, 23.08m,
                PostingKey: "Opening:no-evidence:1", VinculoLaboralId: Vinculo,
                DerechosGenerados: 0m, TruncasGeneradas: 28.08m,
                GoceEfectivo: 5m, Compensaciones: 0m)]));

        var row = Assert.Single(VacationLedgerProjector.Build(
            await _db.VacationMovements.AsNoTracking().ToListAsync()));

        Assert.Equal(0m, row.Ganadas);
        Assert.Equal(28.08m, row.Truncas);
        Assert.Equal(5m, row.Tomadas);
        Assert.Equal(23.08m, row.Saldo);
    }

    [Fact]
    public async Task El_reverso_de_las_piernas_del_cierre_conserva_su_clasificacion_y_es_neutral()
    {
        await _service.RegistrarAperturaAsync(new VacationOpeningInput(
            EmployeeId, D(2026, 1, 1), "Caso reverso de cierre", "tester",
            [new VacationOpeningLineInput(
                VacationMovementBag.Legales, Period, 23.08m,
                PostingKey: "Opening:reversal-close", VinculoLaboralId: Vinculo,
                DerechosGenerados: 0m, TruncasGeneradas: 28.08m,
                GoceEfectivo: 5m, Compensaciones: 0m)]));
        await _service.RegistrarCierrePeriodoAsync(new VacationEarningCloseCommand(
            EmployeeId, Vinculo, Period, Period, 30m, 0m, 0m,
            D(2026, 12, 31), "tester", PostingKeyPrefix: "Close:reversal-close"));

        var transferLegs = await _db.VacationMovements.AsNoTracking()
            .Where(row => row.ReferenceType == VacationMovementReference.Cierre
                          && row.Type == VacationMovementType.Traspaso)
            .ToListAsync();
        Assert.Equal(2, transferLegs.Count);
        Assert.All(transferLegs, movement =>
            Assert.Equal(VacationMovementSourceRecordKey.CierreConsolidacionTruncas, movement.SourceRecordKey));

        foreach (var movement in transferLegs)
        {
            await _service.RegistrarReversoAsync(new VacationReversalInput(
                movement.Id, "Anulación de prueba", "tester", D(2027, 1, 1),
                $"Reversal:close:{movement.Id}"));
        }

        var allMovements = await _db.VacationMovements.AsNoTracking().ToListAsync();
        var row = Assert.Single(VacationLedgerProjector.Build(allMovements));
        Assert.Equal(1.92m, row.Ganadas);
        Assert.Equal(28.08m, row.Truncas);
        Assert.Equal(5m, row.Tomadas);
        Assert.Equal(25m, row.Saldo);
        Assert.Equal(2, allMovements.Count(movement =>
            movement.ReversalOfMovementId is not null
            && movement.SourceRecordKey == VacationMovementSourceRecordKey.CierreConsolidacionTruncas));
    }

    [Fact]
    public async Task La_consolidacion_conserva_consumos_y_compensaciones()
    {
        await _service.RegistrarAperturaAsync(new VacationOpeningInput(
            EmployeeId, D(2026, 1, 1), "Caso con compensación", "tester",
            [new VacationOpeningLineInput(
                VacationMovementBag.Legales, Period, 21.08m,
                PostingKey: "Opening:compensation-close", VinculoLaboralId: Vinculo,
                DerechosGenerados: 0m, TruncasGeneradas: 28.08m,
                GoceEfectivo: 5m, Compensaciones: 2m)]));
        await _service.RegistrarCierrePeriodoAsync(new VacationEarningCloseCommand(
            EmployeeId, Vinculo, Period, Period, 30m, 0m, 0m,
            D(2026, 12, 31), "tester", PostingKeyPrefix: "Close:compensation-close"));

        var row = Assert.Single(VacationLedgerProjector.Build(
            await _db.VacationMovements.AsNoTracking().ToListAsync()));
        var closure = await _db.VacationClosures.AsNoTracking().SingleAsync();

        Assert.Equal(30m, row.Ganadas);
        Assert.Equal(0m, row.Truncas);
        Assert.Equal(5m, row.Tomadas);
        Assert.Equal(2m, row.Compensadas);
        Assert.Equal(23m, row.Saldo);
        Assert.Equal(2m, closure.CompensatedDays);
        Assert.Equal(23m, closure.ClosingBalance);
    }

    [Fact]
    public async Task El_cierre_persiste_las_compensaciones_reconocidas()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-comp",
            PostingKey: "Accrual:comp:1"));

        await _service.RegistrarCompensacionAsync(new VacationCompensationInput(
            EmployeeId, 3m, VacationMovementBag.Legales, D(2026, 12, 1), Period,
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-comp",
            PostingKey: "Compensation:comp:1"));

        await _service.RegistrarCierrePeriodoAsync(new VacationEarningCloseCommand(
            EmployeeId, Vinculo, "EP-comp", Period, 10m, 0m, 0m,
            D(2026, 12, 31), "tester", PostingKeyPrefix: "Close:comp"));

        var closure = await _db.VacationClosures.AsNoTracking().SingleAsync();
        Assert.Equal(10m, closure.RecognizedRights);
        Assert.Equal(3m, closure.CompensatedDays);
    }

    [Fact]
    public async Task Dos_debitos_no_consumen_el_mismo_saldo()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Accrual:debit:1"));

        await _service.RegistrarGoceAsync(new VacationGoceInput(
            EmployeeId, RequestId, 6m, D(2026, 2, 1), Period, VacationMovementBag.Legales,
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Goce:debit:1"));

        await SeedSecondRequestAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarGoceAsync(new VacationGoceInput(
                EmployeeId, RequestId + 1, 6m, D(2026, 3, 1), Period, VacationMovementBag.Legales,
                VinculoLaboralId: Vinculo,
                EarningPeriodId: "EP-2026",
                PostingKey: "Goce:debit:2")));

        Assert.Equal(1, await _db.VacationMovements.CountAsync(row => row.Type == VacationMovementType.Goce));
    }

    [Fact]
    public async Task Un_goce_repartido_por_asignaciones_tambien_descuenta_disponibilidad()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Accrual:split:1"));

        var split = await _service.RegistrarGoceAsync(new VacationGoceInput(
            EmployeeId, RequestId, 6m, D(2026, 2, 1), Period, Bag: null,
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Goce:split:1"));

        _db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = RequestId,
            MovementId = split.MovementId,
            Bag = VacationMovementBag.Legales,
            Period = Period,
            Days = 6m,
            CreatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        await SeedSecondRequestAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarGoceAsync(new VacationGoceInput(
                EmployeeId, RequestId + 1, 6m, D(2026, 3, 1), Period, VacationMovementBag.Legales,
                VinculoLaboralId: Vinculo,
                EarningPeriodId: "EP-2026",
                PostingKey: "Goce:split:2")));
    }

    [Fact]
    public async Task El_goce_asignado_agrupa_bolsa_y_periodo_antes_de_validar()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Accrual:group:1"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarGoceAsignadoAsync(new VacationAssignedGoceInput(
                EmployeeId,
                RequestId,
                D(2026, 2, 1),
                Vinculo,
                "EP-2026",
                "Goce:group:1",
                12m,
                [
                    new VacationAssignedGoceAllocation(VacationMovementBag.Legales, Period, 6m),
                    new VacationAssignedGoceAllocation(VacationMovementBag.Legales, Period, 6m),
                ])));
    }

    [Fact]
    public async Task La_apertura_imputa_truncas_a_su_bolsa()
    {
        await _service.RegistrarAperturaAsync(new VacationOpeningInput(
            EmployeeId,
            D(2026, 1, 1),
            "Apertura con truncas",
            "tester",
            [
                new VacationOpeningLineInput(
                    VacationMovementBag.Legales,
                    Period,
                    Days: 26m,
                    PostingKey: "Opening:bag:1",
                    VinculoLaboralId: Vinculo,
                    DerechosGenerados: 20m,
                    TruncasGeneradas: 10m,
                    GoceEfectivo: 4m,
                    Compensaciones: 0m),
            ],
            OpeningRunId: 30));

        var truncas = await _db.VacationMovements.AsNoTracking()
            .SingleAsync(row => row.SourceRecordKey == "Opening:Truncas");
        Assert.Equal(VacationMovementBag.Truncas, truncas.Bag);
        Assert.Equal(10m, truncas.Days);
    }

    [Fact]
    public async Task Una_solicitud_historica_terminada_no_se_retiene_como_futura()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Accrual:historic-reservation:1"));

        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = RequestId + 10,
            EmployeeId = EmployeeId,
            StartDate = new DateOnly(2025, 1, 1),
            EndDate = new DateOnly(2025, 1, 5),
            CalendarDays = 5m,
            WorkingDays = 5m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        await _service.RegistrarGoceAsync(new VacationGoceInput(
            EmployeeId, RequestId, 10m, D(2026, 2, 1), Period, VacationMovementBag.Legales,
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Goce:historic-reservation:1"));
    }

    [Fact]
    public async Task Legales_y_Truncas_no_consumen_dos_veces_la_misma_disponibilidad()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Accrual:shared-bag:1"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarGoceAsignadoAsync(new VacationAssignedGoceInput(
                EmployeeId,
                RequestId,
                D(2026, 2, 1),
                Vinculo,
                "EP-2026",
                "Goce:shared-bag:1",
                12m,
                [
                    new VacationAssignedGoceAllocation(VacationMovementBag.Legales, Period, 6m),
                    new VacationAssignedGoceAllocation(VacationMovementBag.Truncas, Period, 6m),
                ])));
    }

    [Fact]
    public async Task La_compensacion_no_usa_dias_reservados_por_solicitudes_futuras()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Accrual:reserved:1"));

        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = RequestId + 2,
            EmployeeId = EmployeeId,
            StartDate = new DateOnly(2027, 1, 10),
            EndDate = new DateOnly(2027, 1, 14),
            CalendarDays = 5m,
            WorkingDays = 5m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarCompensacionAsync(new VacationCompensationInput(
                EmployeeId, 6m, VacationMovementBag.Legales, D(2026, 12, 1), Period,
                VinculoLaboralId: Vinculo,
                EarningPeriodId: "EP-2026",
                PostingKey: "Compensation:reserved:1")));
    }

    [Fact]
    public async Task La_PostingKey_es_obligatoria_en_V2_y_no_admite_contenido_distinto()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarDevengoAsync(new VacationAccrualInput(
                EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
                VinculoLaboralId: Vinculo,
                EarningPeriodId: "EP-2026")));

        var input = new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Accrual:conflict:1");

        await _service.RegistrarDevengoAsync(input);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarDevengoAsync(input with { Days = 11m }));
    }

    [Fact]
    public async Task La_apertura_V2_es_idempotente_y_detecta_contenido_distinto()
    {
        var input = new VacationOpeningInput(
            EmployeeId,
            D(2026, 1, 1),
            "Apertura V2",
            "tester",
            [
                new VacationOpeningLineInput(
                    VacationMovementBag.Legales, Period, 30m,
                    PostingKey: "Opening:run:1",
                    VinculoLaboralId: Vinculo),
            ],
            OpeningRunId: 10);

        var first = await _service.RegistrarAperturaAsync(input);
        var second = await _service.RegistrarAperturaAsync(input);

        Assert.Equal(first[0].MovementId, second[0].MovementId);
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.ReferenceType == VacationMovementReference.Apertura));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarAperturaAsync(input with
            {
                Lineas =
                [
                    new VacationOpeningLineInput(
                        VacationMovementBag.Legales, Period, 31m,
                        PostingKey: "Opening:run:1",
                        VinculoLaboralId: Vinculo),
                ],
            }));
    }

    [Fact]
    public async Task No_se_revierte_un_historico_ambiguo()
    {
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Tomadas,
            Bag = VacationMovementBag.Legales,
            Period = Period,
            Date = D(2026, 1, 1),
            Days = -5m,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
            SourceSystem = VacationMovementSource.Historico,
        });
        await _db.SaveChangesAsync();
        var original = await _db.VacationMovements.AsNoTracking().SingleAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RegistrarReversoAsync(new VacationReversalInput(
                original.Id, "Reverso", "tester", D(2026, 2, 1), "Reversal:ambiguous:1")));
    }

    [Fact]
    public async Task Las_escrituras_V2_bajo_suplantacion_se_deniegan()
    {
        var denied = new VacationMovementService(
            new TestDbContextFactory(_options), new DenyWriteGuard(), new FixedClock(Now));

        await Assert.ThrowsAsync<ImpersonationWriteDeniedException>(() =>
            denied.RegistrarCierrePeriodoAsync(new VacationEarningCloseCommand(
                EmployeeId, Vinculo, "EP-2026", Period, 30m, 10m, 4m, D(2026, 12, 31), "tester")));
    }

    private async Task SeedSecondRequestAsync()
    {
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = RequestId + 1,
            EmployeeId = EmployeeId,
            StartDate = new DateOnly(2026, 3, 1),
            EndDate = new DateOnly(2026, 3, 6),
            CalendarDays = 6m,
            WorkingDays = 6m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private static DateOnly D(int year, int month, int day) => new(year, month, day);
}

