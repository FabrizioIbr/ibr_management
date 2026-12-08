using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationLedgerRegularizationApplyTests : IAsyncLifetime
{
    private const int EmployeeId = 6700;
    private const int VacationId = 15210;
    private const string Link = "BUK:6700:2020-01-01";
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private IbrDbContext _db = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => Now.UtcDateTime);
        _connection.CreateFunction("sysutcdatetime", () => Now.UtcDateTime);
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(_options);
        await _db.Database.EnsureCreatedAsync();
        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        _db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId, CompanyId = 2, FullName = "Sonia", Email = "sonia@example.test",
            HireDate = new DateOnly(2020, 1, 1), Status = "activo",
        });
        _db.VacationMovements.AddRange(
            Movement(VacationMovementType.Ajuste, VacationMovementBag.Legales, "2025-2026", 30m,
                VacationOpeningComponent.Derechos),
            Movement(VacationMovementType.Ajuste, VacationMovementBag.Legales, "2025-2026", -30m,
                VacationOpeningComponent.GoceMacro),
            Movement(VacationMovementType.Ajuste, VacationMovementBag.Legales, "2026-2027", -2m,
                VacationOpeningComponent.GoceMacro),
            Movement(VacationMovementType.Truncas, VacationMovementBag.Truncas, "2026-2027", 25.75m,
                VacationOpeningComponent.Truncas));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Sonia_aplica_solo_con_aprobacion_y_reintento_es_idempotente()
    {
        var factory = new TestDbContextFactory(_options);
        var simulator = new VacationLedgerRegularizationSimulationService(factory);
        var service = new VacationLedgerRegularizationApplyService(
            factory, simulator, new AllowAllWriteGuard(), new FixedClock(Now));
        var right = new VacationRegularizationRightTarget(
            "2025-2026", 29.4167m, Link, "2025-2026", true, true);
        var aggregates = new[]
        {
            new VacationRegularizationAggregateConsumptionTarget(
                VacationId, 27m, "2025-2026", 30m, 29.4167m, 24.4167m, 5m,
                Link, "2025-2026", true, true),
            new VacationRegularizationAggregateConsumptionTarget(
                VacationId, 27m, "2026-2027", 2m, 2.5833m, 2.5833m, 0m,
                Link, "2026-2027", true, true),
        };
        var dryRun = await service.ExecuteAsync(new VacationLedgerRegularizationApplyCommand(
            EmployeeId, [right], [], aggregates));
        Assert.Equal("DryRun", dryRun.Status);
        Assert.Equal(4, await _db.VacationMovements.CountAsync());

        var approved = new VacationLedgerRegularizationApplyCommand(
            EmployeeId, [right], [], aggregates, DryRun: false, CandidateApproved: true,
            ApprovedSimulationKey: dryRun.Simulation.SimulationKey, Actor: "auditor@example.test");
        var applied = await service.ExecuteAsync(approved);
        Assert.Equal("Aplicada", applied.Status);
        Assert.Equal(3, applied.MovementsInserted);
        Assert.Equal(7, await _db.VacationMovements.CountAsync());
        Assert.Equal(0, await _db.VacationRequestAssignments.CountAsync());
        Assert.Equal(4, await _db.VacationMovements.CountAsync(item => item.PostingKey!.StartsWith("Opening:")));
        var previous = applied.Simulation.After.Single(row => row.Period == "2025-2026");
        var current = applied.Simulation.After.Single(row => row.Period == "2026-2027");
        Assert.Equal(29.4167m, previous.Ganadas);
        Assert.Equal(29.4167m, previous.Tomadas);
        Assert.Equal(2.5833m, current.Tomadas);
        Assert.Equal(25.75m, current.Truncas);
        Assert.Equal(23.1667m, applied.Simulation.After.Sum(row => row.Saldo));
        Assert.Equal(29.4167m, (await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == EmployeeId && row.Period == "2025-2026" && row.BagType == VacationLedgerCategory.Legales)).EarnedDays);

        var repeated = await service.ExecuteAsync(approved);
        Assert.Equal("YaAplicada", repeated.Status);
        Assert.Equal(7, await _db.VacationMovements.CountAsync());
        Assert.Equal(0, repeated.MovementsInserted);
    }

    [Fact]
    public async Task Escritura_sin_aprobacion_explicita_se_rechaza()
    {
        var service = new VacationLedgerRegularizationApplyService(
            new TestDbContextFactory(_options),
            new VacationLedgerRegularizationSimulationService(new TestDbContextFactory(_options)),
            new AllowAllWriteGuard(), new FixedClock(Now));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(
            new VacationLedgerRegularizationApplyCommand(EmployeeId, [], [], DryRun: false)));
        Assert.Equal(4, await _db.VacationMovements.CountAsync());
    }

    private static VacationMovement Movement(string type, string bag, string period, decimal days, string source) => new()
    {
        EmployeeId = EmployeeId, Type = type, Bag = bag, Period = period,
        Date = new DateOnly(2026, 12, 7), Days = days,
        ReferenceType = VacationMovementReference.Apertura, State = VacationMovementState.Vigente,
        VinculoLaboralId = Link, EarningPeriodId = period, SourceSystem = VacationMovementSource.Opening,
        SourceRecordKey = source, PostingKey = $"Opening:{period}:{source}:{Guid.NewGuid():N}", CreatedAt = Now.UtcDateTime,
    };
}
