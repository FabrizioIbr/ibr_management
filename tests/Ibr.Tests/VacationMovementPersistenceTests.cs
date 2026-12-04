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
    public async Task Cierre_de_periodo_es_idempotente_y_conserva_derechos()
    {
        await _service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, 10m, VacationMovementBag.Legales, Period, D(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: "EP-2026",
            PostingKey: "Accrual:close:1"));

        var command = new VacationEarningCloseCommand(
            EmployeeId,
            Vinculo,
            "EP-2026",
            Period,
            TargetRight: 30m,
            RecognizedRights: 10m,
            ConsumedDays: 4m,
            ClosureDate: D(2026, 12, 31),
            Actor: "tester",
            PostingKeyPrefix: "Close:EP-2026");

        var first = await _service.RegistrarCierrePeriodoAsync(command);
        var second = await _service.RegistrarCierrePeriodoAsync(command);

        Assert.Equal(3, first.Count);
        Assert.Equal(first.Select(row => row.MovementId), second.Select(row => row.MovementId));
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Devengo && row.PostingKey!.StartsWith("Close:EP-2026")));
        Assert.Equal(2, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Traspaso && row.PostingKey!.StartsWith("Close:EP-2026")));

        var rights = await _db.VacationMovements
            .Where(row => row.EmployeeId == EmployeeId && row.State == VacationMovementState.Vigente)
            .SumAsync(row => row.Days);
        Assert.Equal(30m, rights);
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

        Assert.Contains("Sin cuenta operativa", error.Message);
    }

    private static DateOnly D(int year, int month, int day) => new(year, month, day);
}
