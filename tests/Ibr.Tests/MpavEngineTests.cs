using Ibr.Application.Vacations.Mpav;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations.Mpav;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;

namespace Ibr.Tests;

/// <summary>MPAV: planificador adaptativo, máquina de estados, replan y auditoría.</summary>
public sealed class MpavEngineTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 11, 27);

    private readonly ITestOutputHelper _output;
    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private MpavService _service = null!;

    public MpavEngineTests(ITestOutputHelper output) => _output = output;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        _connection.CreateFunction("getutcdate", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true });
        _db.Employees.Add(new Employee
        {
            EmployeeId = 1,
            CompanyId = 2,
            FullName = "Colaborador MPAV",
            Email = "mpav@example.test",
            Status = "activo",
            HireDate = new DateOnly(2020, 1, 1)
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _service = new MpavService(new TestDbContextFactory(options), new FixedClock(Now));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public void test_plan_estandar()
    {
        var plan = MpavPlanner.Plan(new MpavPlanInput(3000, 0, 0, 3000, 12, false, MpavParameters.Default));

        Assert.False(plan.IsBlocked);
        Assert.Equal(MpavPlanMode.Fraccionamiento, plan.Mode);
        Assert.Equal([700, 800, 1500], plan.Steps.Select(step => step.DaysCents));
    }

    [Fact]
    public void test_plan_decimal()
    {
        var plan = MpavPlanner.Plan(new MpavPlanInput(2934, 0, 0, 2934, 12, false, MpavParameters.Default));

        Assert.False(plan.IsBlocked);
        Assert.Equal(734, plan.Steps[0].DaysCents);
        Assert.True(plan.Steps[0].IncludesDecimal);
        Assert.Equal(800, plan.Steps[1].DaysCents);
        Assert.False(plan.Steps[1].IncludesDecimal);
        Assert.Equal(2934, plan.Steps.Sum(step => step.DaysCents));
    }

    [Fact]
    public async Task test_cancel_block1_resequences()
    {
        var period = await SeedPeriodAsync(totalCents: 2934, accruedCents: 2934);
        var first = await CreateAsync(period, 734, mandatory: true);
        var second = await CreateAsync(period, 800, mandatory: true);

        await _service.CancelBlockAsync(first.Id, null, "jefe", "ya no aplica");

        var view = await _service.GetPeriodAsync(period.Id);
        Assert.NotNull(view);
        var live = Assert.Single(view!.Blocks);
        Assert.Equal(second.Id, live.Id);
        Assert.Equal(1, live.Order);              // no queda orden=2 sin orden=1
        Assert.Equal(834, live.DaysCents);        // el decimal huérfano se reasigna
        Assert.True(live.IncludesDecimal);

        var audit = await _db.MpavAudits.AsNoTracking()
            .SingleAsync(row => row.PeriodId == period.Id && row.Action == "CANCEL_REPLAN");
        _output.WriteLine($"Action: {audit.Action} | Actor: {audit.Actor} | Reason: {audit.Reason}");
        _output.WriteLine("BEFORE: " + audit.BeforeJson);
        _output.WriteLine("AFTER:  " + audit.AfterJson);
    }

    [Fact]
    public async Task test_replan_decimal_must_not_land_on_taken_block()
    {
        // FALLA A PROPÓSITO hoy: replan() suma el decimal al primer bloque vivo, aunque sea TAKEN.
        // No se corrige hasta aprobar el plan de Fase 1.
        var period = await SeedPeriodAsync(totalCents: 2934, accruedCents: 2934, decimalConsumed: false);
        _db.MpavBlocks.AddRange(
            new MpavBlock
            {
                PeriodId = period.Id,
                Order = 1,
                DaysCents = 700,
                State = MpavBlockState.Taken,
                IncludesDecimal = false,
                Mandatory = true,
                StartDate = Today,
                EndDate = Today.AddDays(6),
                CreatedAt = Now.UtcDateTime,
                UpdatedAt = Now.UtcDateTime
            },
            new MpavBlock
            {
                PeriodId = period.Id,
                Order = 2,
                DaysCents = 800,
                State = MpavBlockState.Planned,
                IncludesDecimal = false,
                Mandatory = true,
                StartDate = Today.AddDays(7),
                EndDate = Today.AddDays(15),
                CreatedAt = Now.UtcDateTime,
                UpdatedAt = Now.UtcDateTime
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var view = await _service.ReplanAsync(period.Id, "jefe", "el decimal no debe ir a un bloque TAKEN");

        var taken = view.Blocks.Single(block => block.State == MpavBlockState.Taken);
        var planned = view.Blocks.Single(block => block.State == MpavBlockState.Planned);
        Assert.Equal(700, taken.DaysCents);   // falla hoy: 734
        Assert.Equal(834, planned.DaysCents); // el decimal debe ir al bloque planificado
    }

    [Fact]
    public async Task test_cancel_block1_with_taken_decimal()
    {
        var period = await SeedPeriodAsync(totalCents: 2934, accruedCents: 2934, decimalConsumed: true);
        var first = await CreateAsync(period, 734, mandatory: true);
        var second = await CreateAsync(period, 800, mandatory: true);

        await _service.CancelBlockAsync(first.Id, null, "jefe", "decimal ya consumido");

        var live = Assert.Single((await _service.GetPeriodAsync(period.Id))!.Blocks);
        Assert.Equal(second.Id, live.Id);
        Assert.Equal(1, live.Order);
        Assert.Equal(800, live.DaysCents);
        Assert.False(live.IncludesDecimal);
    }

    [Fact]
    public async Task test_cancel_breaks_adelanto()
    {
        var period = await SeedPeriodAsync(totalCents: 3000, accruedCents: 0, maxAdelanto: 1);
        var first = await CreateAsync(period, 700, mandatory: false);
        await CreateAsync(period, 700, mandatory: false);

        var error = await Assert.ThrowsAsync<MpavDomainException>(
            () => _service.CancelBlockAsync(first.Id, null, "jefe", "prueba adelanto"));
        Assert.Equal("CANCEL_BLOCKED_BY_ADELANTO", error.Code);
        Assert.Contains("A=", error.Detail);
    }

    [Fact]
    public async Task test_concurrent_cancel()
    {
        var period = await SeedPeriodAsync(totalCents: 3000, accruedCents: 3000);
        var first = await CreateAsync(period, 700, mandatory: false);
        var second = await CreateAsync(period, 700, mandatory: false);

        var tasks = new[]
        {
            _service.CancelBlockAsync(first.Id, null, "jefe-a", "concurrente"),
            _service.CancelBlockAsync(second.Id, null, "jefe-b", "concurrente")
        };
        await Task.WhenAll(tasks);

        var view = await _service.GetPeriodAsync(period.Id);
        Assert.NotNull(view);
        Assert.Empty(view!.Blocks); // todas canceladas: no quedan bloques vivos
        var stored = await _db.MpavBlocks.AsNoTracking().Where(block => block.PeriodId == period.Id).ToListAsync();
        Assert.Equal(2, stored.Count(block => block.State == MpavBlockState.Cancelled));
    }

    [Fact]
    public async Task test_replan_idempotent()
    {
        var period = await SeedPeriodAsync(totalCents: 2934, accruedCents: 2934);
        await CreateAsync(period, 734, mandatory: true);
        await CreateAsync(period, 800, mandatory: true);

        await _service.ReplanAsync(period.Id, "jefe", "replan 1");
        var firstRun = (await _service.GetPeriodAsync(period.Id))!;
        await _service.ReplanAsync(period.Id, "jefe", "replan 2");
        var secondRun = (await _service.GetPeriodAsync(period.Id))!;

        Assert.Equal(firstRun.Blocks.Select(block => (block.Order, block.DaysCents)), secondRun.Blocks.Select(block => (block.Order, block.DaysCents)));
        Assert.Equal([734, 800], secondRun.Blocks.Select(block => block.DaysCents));
        var audits = await _db.MpavAudits.AsNoTracking()
            .CountAsync(audit => audit.PeriodId == period.Id && audit.Action == "REPLAN");
        Assert.Equal(2, audits);
    }

    [Fact]
    public async Task test_max_goce_respected()
    {
        var maxGoce = Today.AddDays(20);
        var period = await SeedPeriodAsync(totalCents: 3000, accruedCents: 3000, maxGoceDate: maxGoce);
        var block = await CreateAsync(period, 700, mandatory: false, end: Today.AddDays(9));

        await _service.ReplanAsync(period.Id, "jefe", "replan max goce");
        var view = await _service.GetPeriodAsync(period.Id);
        Assert.All(view!.Blocks, item => Assert.True(item.EndDate <= maxGoce));

        var error = await Assert.ThrowsAsync<MpavDomainException>(
            () => CreateAsync(period, 100, mandatory: false, end: maxGoce.AddDays(5)));
        Assert.Equal("BLOCK_EXCEEDS_MAX_GOce", error.Code);
    }

    [Fact]
    public async Task test_flex_mode_no_resequence()
    {
        var plan = MpavPlanner.Plan(new MpavPlanInput(750, 0, 0, 750, 12, false, MpavParameters.Default));
        Assert.Equal(MpavPlanMode.Flex, plan.Mode);
        Assert.Single(plan.Steps);
        Assert.Equal(750, plan.Steps[0].DaysCents);

        var period = await SeedPeriodAsync(totalCents: 750, accruedCents: 750);
        var block = await CreateAsync(period, 750, mandatory: false);
        await _service.CancelBlockAsync(block.Id, null, "jefe", "flex");

        var view = await _service.GetPeriodAsync(period.Id);
        Assert.Empty(view!.Blocks); // no se crea un orden=2 artificial
    }

    [Fact]
    public async Task test_audit_diff()
    {
        var period = await SeedPeriodAsync(totalCents: 3000, accruedCents: 3000);
        await CreateAsync(period, 700, mandatory: false);
        await CreateAsync(period, 800, mandatory: false);

        await _service.ReplanAsync(period.Id, "jefe-auditor", "ajuste manual");

        var audit = await _db.MpavAudits.AsNoTracking()
            .SingleAsync(row => row.PeriodId == period.Id && row.Action == "REPLAN");
        Assert.Equal("ajuste manual", audit.Reason);
        Assert.Equal("jefe-auditor", audit.Actor);
        Assert.False(string.IsNullOrWhiteSpace(audit.BeforeJson));
        Assert.False(string.IsNullOrWhiteSpace(audit.AfterJson));
        Assert.Contains("\"Blocks\"", audit.AfterJson);

        _output.WriteLine($"Action: {audit.Action} | Actor: {audit.Actor} | Reason: {audit.Reason}");
        _output.WriteLine("BEFORE: " + audit.BeforeJson);
        _output.WriteLine("AFTER:  " + audit.AfterJson);
    }

    private async Task<MpavPeriod> SeedPeriodAsync(
        int totalCents, int accruedCents, bool decimalConsumed = false, int maxAdelanto = 0,
        DateOnly? maxGoceDate = null)
    {
        var period = new MpavPeriod
        {
            EmployeeId = 1,
            PeriodLabel = $"2026-2027-{Guid.NewGuid():N}",
            TotalCents = totalCents,
            AccruedTodayCents = accruedCents,
            DecimalConsumed = decimalConsumed,
            PeriodStartDate = new DateOnly(2026, 1, 1),
            MaxGoceDate = maxGoceDate ?? new DateOnly(2028, 12, 31),
            Mode = MpavPlanMode.Fraccionamiento,
            CreatedAt = Now.UtcDateTime,
            UpdatedAt = Now.UtcDateTime
        };
        _db.MpavPeriods.Add(period);
        _db.MpavConfigs.Add(new MpavConfig
        {
            Id = 1,
            MaxAdelanto = maxAdelanto,
            PermiteCancelarObligatorio = true,
            PermiteCancelarAprobado = true,
            UpdatedAt = Now.UtcDateTime
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return period;
    }

    private Task<MpavBlockView> CreateAsync(
        MpavPeriod period, int daysCents, bool mandatory, DateOnly? end = null) =>
        _service.CreateBlockAsync(
            period.Id,
            daysCents,
            Today,
            end ?? Today.AddDays(Math.Max(1, (int)Math.Ceiling(daysCents / 100m)) - 1),
            mandatory,
            "jefe",
            "creación de prueba");
}
