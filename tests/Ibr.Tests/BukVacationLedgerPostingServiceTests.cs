using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class BukVacationLedgerPostingServiceTests : IAsyncLifetime
{
    private const int EmployeeId = 601;
    private const int RequestId = 96001;
    private const string Vinculo = "BUK:601:2024-01-01";
    private static readonly DateOnly HireDate = new(2024, 1, 1);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private IConfiguration _configuration = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(_options);
        await _db.Database.EnsureCreatedAsync();

        _configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Vacations:PriorizarLegales"] = "true",
            })
            .Build();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        _db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId,
            CompanyId = 2,
            FullName = "Buk Ledger",
            Email = "buk.ledger@example.test",
            DocumentType = "DNI",
            DocumentNumber = "60100001",
            HireDate = HireDate,
            Status = "activo",
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Integracion_desactivada_no_escribe()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);

        var result = await CreateService(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero),
            enabled: false, dryRun: false).ProcessAsync();

        Assert.False(result.Enabled);
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row => row.Type == VacationMovementType.Goce));
    }

    [Fact]
    public async Task DryRun_reporta_sin_escribir()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);

        var result = await CreateService(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: true).ProcessAsync();

        var item = Assert.Single(result.Items);
        Assert.Equal(VacationBukPostingAction.DryRun, item.Action);
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row => row.Type == VacationMovementType.Goce));
    }

    [Fact]
    public async Task Solicitud_pasada_publica_goce_idempotente()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);

        var now = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        var first = await CreateService(now, enabled: true, dryRun: false).ProcessAsync();
        var second = await CreateService(now, enabled: true, dryRun: false).ProcessAsync();

        Assert.Equal(VacationBukPostingAction.Posted, Assert.Single(first.Items).Action);
        Assert.Equal(VacationBukPostingAction.Skipped, Assert.Single(second.Items).Action);

        var goce = await _db.VacationMovements.AsNoTracking()
            .SingleAsync(row => row.Type == VacationMovementType.Goce);
        Assert.Equal(-5m, goce.Days);
        Assert.Equal(Vinculo, goce.VinculoLaboralId);
        Assert.StartsWith("BukRequest:", goce.PostingKey);
        Assert.Equal(1, await _db.VacationRequestAssignments.CountAsync());
    }

    [Fact]
    public async Task Solicitud_futura_solo_reserva_sin_goce()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2027, 1, 10), new DateOnly(2027, 1, 14), 5m);

        var result = await CreateService(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false).ProcessAsync();

        Assert.Equal(VacationBukPostingAction.Reserved, Assert.Single(result.Items).Action);
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row => row.Type == VacationMovementType.Goce));
    }

    [Fact]
    public async Task Erick_solicitudes_posteriores_al_corte_se_publican_aunque_tengan_planes_BukIncorporado()
    {
        const int erickEmployeeId = 6887;
        const int pastRequestId = 34350;
        const int futureRequestId = 37584;
        const int openingRunId = 847;
        const string erickVinculo = "BUK:6887:2024-01-01";
        _db.Employees.Add(new Employee
        {
            EmployeeId = erickEmployeeId, CompanyId = 2, FullName = "Erick",
            Email = "erick@example.test", DocumentType = "DNI", DocumentNumber = "68870001",
            HireDate = new DateOnly(2024, 1, 1), Status = "activo",
        });

        _db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = erickEmployeeId, Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales, Period = "2025-2026",
                Date = new DateOnly(2026, 11, 30), Days = 30m,
                ReferenceType = VacationMovementReference.Apertura, State = VacationMovementState.Vigente,
                CreatedBy = "opening", CreatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
                VinculoLaboralId = erickVinculo, EarningPeriodId = "2025-2026",
                PostingKey = "Opening:847:earned", SourceSystem = VacationMovementSource.Opening,
                OpeningRunId = openingRunId,
            },
            new VacationMovement
            {
                EmployeeId = erickEmployeeId, Type = VacationMovementType.Goce,
                Bag = VacationMovementBag.Legales, Period = "2025-2026",
                Date = new DateOnly(2026, 10, 10), Days = -8m,
                ReferenceType = VacationMovementReference.Manual, State = VacationMovementState.Vigente,
                CreatedBy = "opening", CreatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
                VinculoLaboralId = erickVinculo, EarningPeriodId = "2025-2026",
                PostingKey = "Opening:847:historic-goce", SourceSystem = VacationMovementSource.Opening,
                OpeningRunId = openingRunId,
            });
        _db.VacationRequests.AddRange(Enumerable.Range(1, 250).Select(index => new VacationRequest
            {
                VacationId = 10_000 + index,
                EmployeeId = erickEmployeeId,
                StartDate = new DateOnly(2025, 1, 1).AddDays(index - 1),
                EndDate = new DateOnly(2025, 1, 1).AddDays(index - 1),
                CalendarDays = 1m,
                WorkingDays = 1m,
                Status = "approved",
                EstadoMapeo = VacationRequestMapeoEstado.Pendiente,
                RequiereAuditoria = false,
            }));
        _db.VacationRequests.AddRange(
            new VacationRequest
            {
                VacationId = pastRequestId, EmployeeId = erickEmployeeId,
                StartDate = new DateOnly(2026, 12, 2), EndDate = new DateOnly(2026, 12, 2),
                CalendarDays = 1m, WorkingDays = 1m, Status = "approved",
                EstadoMapeo = VacationRequestMapeoEstado.Pendiente, RequiereAuditoria = false,
                ApprovedAt = new DateTime(2026, 12, 14),
            },
            new VacationRequest
            {
                VacationId = futureRequestId, EmployeeId = erickEmployeeId,
                StartDate = new DateOnly(2026, 12, 17), EndDate = new DateOnly(2026, 12, 17),
                CalendarDays = 1m, WorkingDays = 1m, Status = "approved",
                EstadoMapeo = VacationRequestMapeoEstado.Pendiente, RequiereAuditoria = false,
                ApprovedAt = new DateTime(2026, 12, 14),
            });
        _db.VacationPlans.AddRange(
            new VacationPlan
            {
                Id = 521, EmployeeId = erickEmployeeId, SolicitudId = pastRequestId,
                FechaInicioPropuesta = new DateOnly(2026, 12, 2), FechaFinPropuesta = new DateOnly(2026, 12, 2),
                DiasPropuestos = 1m, Estado = VacationPlanStatus.Confirmado,
                Origen = VacationPlanOrigin.BukIncorporado, DesgloseBolsas = "[{\"Tipo\":\"Disponible\",\"Dias\":1}]",
            },
            new VacationPlan
            {
                Id = 892, EmployeeId = erickEmployeeId, SolicitudId = futureRequestId,
                FechaInicioPropuesta = new DateOnly(2026, 12, 17), FechaFinPropuesta = new DateOnly(2026, 12, 17),
                DiasPropuestos = 1m, Estado = VacationPlanStatus.Confirmado,
                Origen = VacationPlanOrigin.BukIncorporado, DesgloseBolsas = "[{\"Tipo\":\"Disponible\",\"Dias\":1}]",
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateService(
            new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false, maxRequests: 250).ProcessAsync();

        var past = Assert.Single(result.Items, item => item.VacationId == pastRequestId);
        var future = Assert.Single(result.Items, item => item.VacationId == futureRequestId);
        Assert.Equal(252, result.Evaluated);
        Assert.Equal(250, result.Items.Count(item => item.Action == VacationBukPostingAction.Skipped));
        Assert.Equal(VacationBukPostingAction.Posted, past.Action);
        Assert.Equal(VacationBukPostingAction.Reserved, future.Action);
        Assert.Equal(1m, Assert.Single(past.Allocations).Days);
        Assert.Equal(VacationMovementBag.Legales, Assert.Single(past.Allocations).Bag);
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Goce && row.ReferenceId == pastRequestId
            && row.State == VacationMovementState.Vigente));
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Goce && row.ReferenceId == futureRequestId
            && row.State == VacationMovementState.Vigente));

        var retry = await CreateService(
            new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false, maxRequests: 250).ProcessAsync();
        var pastRetry = Assert.Single(retry.Items, item => item.VacationId == pastRequestId);
        Assert.True(pastRetry.Action == VacationBukPostingAction.Skipped,
            $"{pastRetry.Detail}; goce=" + await _db.VacationMovements.AsNoTracking()
                .Where(row => row.ReferenceId == pastRequestId && row.Type == VacationMovementType.Goce)
                .Select(row => row.PostingKey + "|" + row.Period + "|" + row.VinculoLaboralId + "|" + row.Days)
                .FirstOrDefaultAsync());
        Assert.Equal(VacationBukPostingAction.Reserved,
            Assert.Single(retry.Items, item => item.VacationId == futureRequestId).Action);
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Goce && row.ReferenceId == pastRequestId
            && row.State == VacationMovementState.Vigente));
    }

    [Fact]
    public async Task Al_transcurrir_los_dias_la_reserva_se_convierte_en_goce()
    {
        await SeedAccrualAsync(20m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 10), 10m);

        var first = await CreateService(new DateTimeOffset(2026, 2, 5, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false).ProcessAsync();
        Assert.Equal(VacationBukPostingAction.Posted, Assert.Single(first.Items).Action);

        var firstGoce = await _db.VacationMovements.AsNoTracking()
            .SingleAsync(row => row.Type == VacationMovementType.Goce && row.State == VacationMovementState.Vigente);
        Assert.True(Math.Abs(firstGoce.Days) < 10m);

        var second = await CreateService(new DateTimeOffset(2026, 2, 10, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false).ProcessAsync();
        var secondItem = Assert.Single(second.Items);
        Assert.True(secondItem.Action == VacationBukPostingAction.Posted, secondItem.Detail);

        Assert.Equal(-10m, await _db.VacationMovements
            .Where(row => row.Type == VacationMovementType.Goce && row.State == VacationMovementState.Vigente)
            .SumAsync(row => row.Days));
        var latest = await _db.VacationMovements.AsNoTracking()
            .Where(row => row.Type == VacationMovementType.Goce
                          && row.State == VacationMovementState.Vigente
                          && row.ReversalOfMovementId == null)
            .OrderByDescending(row => row.Id)
            .FirstAsync();
        Assert.Equal(-10m, latest.Days);
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row => row.ReversalOfMovementId != null));
    }

    [Fact]
    public async Task Bianco_35604_reprocesada_sin_cambio_conserva_sus_dos_dias_en_2025_2026()
    {
        const int biancoId = 13664;
        const int vacationId = 35604;
        const string link = "BUK:13664:2023-01-19";
        var start = new DateOnly(2025, 12, 15);
        var end = new DateOnly(2025, 12, 16);
        _db.Employees.Add(new Employee
        {
            EmployeeId = biancoId, CompanyId = 2, FullName = "Bianco",
            Email = "bianco@example.test", DocumentType = "DNI", DocumentNumber = "13664001",
            HireDate = new DateOnly(2023, 1, 19), Status = "activo",
        });
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = vacationId, EmployeeId = biancoId,
            StartDate = start, EndDate = end, CalendarDays = 2m, WorkingDays = 2m,
            Status = "approved", ApprovedAt = new DateTime(2025, 12, 1),
        });
        _db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = biancoId, Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales, Period = "2025-2026",
                Date = new DateOnly(2025, 1, 19), Days = 30m,
                ReferenceType = VacationMovementReference.Apertura, State = VacationMovementState.Vigente,
                VinculoLaboralId = link, EarningPeriodId = "2025-2026",
            },
            new VacationMovement
            {
                EmployeeId = biancoId, Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales, Period = "2024-2025",
                Date = new DateOnly(2024, 1, 19), Days = 30m,
                ReferenceType = VacationMovementReference.Apertura, State = VacationMovementState.Vigente,
                VinculoLaboralId = link, EarningPeriodId = "2024-2025",
            },
            new VacationMovement
            {
                EmployeeId = biancoId, Type = VacationMovementType.Goce,
                Bag = VacationMovementBag.Legales, Period = "2025-2026",
                Date = end, Days = -2m,
                ReferenceType = VacationMovementReference.Solicitud, ReferenceId = vacationId,
                State = VacationMovementState.Vigente,
                VinculoLaboralId = link, EarningPeriodId = "2025-2026",
                PostingKey = "BukRequest:35604:20251215:20251216:20251216:2:1:0",
            });
        await _db.SaveChangesAsync();
        var goce = await _db.VacationMovements.SingleAsync(row => row.ReferenceId == vacationId);
        _db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = vacationId, MovementId = goce.Id,
            Bag = VacationMovementBag.Legales, Period = "2025-2026", Days = 2m,
            VinculoLaboralId = link, EarningPeriodId = "2025-2026", CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateService(
            new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false).ProcessAsync(employeeId: biancoId);

        var item = Assert.Single(result.Items);
        Assert.Equal(VacationBukPostingAction.Skipped, item.Action);
        _db.ChangeTracker.Clear();
        var stored = await _db.VacationRequestAssignments.AsNoTracking()
            .SingleAsync(row => row.VacationId == vacationId);
        Assert.Equal("2025-2026", stored.Period);
        Assert.Equal(2m, stored.Days);
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Goce && row.ReferenceId == vacationId
            && row.State == VacationMovementState.Vigente));
    }

    [Fact]
    public async Task Goce_en_curso_con_incremento_preserva_dias_contabilizados_y_asigna_solo_incremento()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 10), 10m);
        var firstClock = new DateTimeOffset(2026, 2, 5, 12, 0, 0, TimeSpan.Zero);

        var first = await CreateService(firstClock, enabled: true, dryRun: false).ProcessAsync();
        Assert.Equal(VacationBukPostingAction.Posted, Assert.Single(first.Items).Action);
        var firstAssignment = await _db.VacationRequestAssignments.AsNoTracking()
            .SingleAsync(row => row.VacationId == RequestId);
        Assert.Equal("2026-2027", firstAssignment.Period);
        Assert.Equal(5m, firstAssignment.Days);

        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId, Type = VacationMovementType.Devengo,
            Bag = VacationMovementBag.Legales, Period = "2025-2026",
            Date = new DateOnly(2025, 2, 10), Days = 5m,
            ReferenceType = VacationMovementReference.Manual, State = VacationMovementState.Vigente,
            VinculoLaboralId = Vinculo, EarningPeriodId = "2025-2026",
            PostingKey = "Accrual:prior-period:five",
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var second = await CreateService(
            new DateTimeOffset(2026, 2, 10, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false).ProcessAsync();
        var secondItem = Assert.Single(second.Items);
        Assert.True(secondItem.Action == VacationBukPostingAction.Posted, secondItem.Detail);

        _db.ChangeTracker.Clear();
        var liveGoce = await _db.VacationMovements.AsNoTracking()
            .Where(row => row.Type == VacationMovementType.Goce && row.ReferenceId == RequestId
                          && row.State == VacationMovementState.Vigente && row.ReversalOfMovementId == null)
            .OrderByDescending(row => row.Id).FirstAsync();
        var assignments = await _db.VacationRequestAssignments.AsNoTracking()
            .Where(row => row.MovementId == liveGoce.Id).OrderBy(row => row.Period).ToListAsync();
        Assert.Equal(10m, assignments.Sum(row => row.Days));
        Assert.Equal(5m, assignments.Single(row => row.Period == "2026-2027").Days);
        Assert.Equal(5m, assignments.Single(row => row.Period == "2025-2026").Days);

        var retry = await CreateService(
            new DateTimeOffset(2026, 2, 10, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false).ProcessAsync();
        var retryItem = Assert.Single(retry.Items);
        Assert.True(retryItem.Action == VacationBukPostingAction.Skipped, retryItem.Detail);
        Assert.Equal(3, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Goce && row.ReferenceId == RequestId
            && row.State == VacationMovementState.Vigente));
    }

    [Fact]
    public async Task Cancelacion_revierte_el_goce()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);

        var now = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        await CreateService(now, enabled: true, dryRun: false).ProcessAsync();

        var request = await _db.VacationRequests.SingleAsync(row => row.VacationId == RequestId);
        request.Status = "cancelled";
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateService(now, enabled: true, dryRun: false).ProcessAsync();

        Assert.Equal(VacationBukPostingAction.Reversed, Assert.Single(result.Items).Action);
        Assert.Equal(0m, await _db.VacationMovements
            .Where(row => row.Type == VacationMovementType.Goce
                          && row.State == VacationMovementState.Vigente)
            .SumAsync(row => row.Days));
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row => row.ReversalOfMovementId != null));
    }

    [Fact]
    public async Task Clasifica_cobertura_de_apertura_y_solo_publica_consumos_posteriores()
    {
        const int coveredId = 97001;
        const int crossingId = 97002;
        const int newId = 97003;
        await SeedAccrualAsync(30m, "2026-2027");
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Ajuste,
            Bag = VacationMovementBag.Legales,
            Period = "2026-2027",
            Date = new DateOnly(2026, 1, 1),
            Days = 1m,
            ReferenceType = VacationMovementReference.Apertura,
            State = VacationMovementState.Vigente,
            CreatedBy = "tester",
            CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            VinculoLaboralId = Vinculo,
            EarningPeriodId = "2026-2027",
            PostingKey = $"Opening:{EmployeeId}:coverage",
            SourceSystem = VacationMovementSource.Opening,
            SourceRecordKey = VacationOpeningComponent.Derechos,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        await SeedRequestAsync(coveredId, new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 5), 5m);
        await SeedRequestAsync(crossingId, new DateOnly(2025, 12, 30), new DateOnly(2026, 1, 2), 4m);
        await SeedRequestAsync(newId, new DateOnly(2026, 1, 15), new DateOnly(2026, 1, 20), 6m);

        var result = await CreateService(new DateTimeOffset(2026, 1, 25, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false).ProcessAsync();

        var covered = Assert.Single(result.Items, item => item.VacationId == coveredId);
        Assert.Equal(VacationBukPostingAction.Skipped, covered.Action);
        Assert.Contains("Cubierta por la apertura", covered.Detail);

        var crossing = Assert.Single(result.Items, item => item.VacationId == crossingId);
        Assert.Equal(VacationBukPostingAction.Review, crossing.Action);
        Assert.Contains("cruza el corte", crossing.Detail);

        var current = Assert.Single(result.Items, item => item.VacationId == newId);
        Assert.Equal(VacationBukPostingAction.Posted, current.Action);

        // La cubierta no crea goce; sólo la solicitud posterior.
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Goce && row.ReferenceId == newId));
    }

    [Fact]
    public async Task Solicitud_solapada_requiere_revision()
    {
        await SeedAccrualAsync(20m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);
        await SeedRequestAsync(RequestId + 1, new DateOnly(2026, 2, 4), new DateOnly(2026, 2, 8), 5m);

        var result = await CreateService(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false).ProcessAsync();

        Assert.All(result.Items, item => Assert.Equal(VacationBukPostingAction.Review, item.Action));
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row => row.Type == VacationMovementType.Goce));
    }

    [Fact]
    public async Task Reaprobacion_con_las_mismas_fechas_republica_con_nueva_identidad()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);
        var now = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

        await CreateService(now, enabled: true, dryRun: false).ProcessAsync();

        var request = await _db.VacationRequests.SingleAsync(row => row.VacationId == RequestId);
        request.Status = "cancelled";
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        await CreateService(now, enabled: true, dryRun: false).ProcessAsync();

        request = await _db.VacationRequests.SingleAsync(row => row.VacationId == RequestId);
        request.Status = "approved";
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateService(now, enabled: true, dryRun: false).ProcessAsync();

        var item = Assert.Single(result.Items);
        Assert.True(item.Action == VacationBukPostingAction.Posted, item.Detail);
        Assert.Equal(-5m, await _db.VacationMovements
            .Where(row => row.Type == VacationMovementType.Goce && row.State == VacationMovementState.Vigente)
            .SumAsync(row => row.Days));
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row => row.ReversalOfMovementId != null));
        Assert.Equal(2, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Goce && row.ReversalOfMovementId == null));
    }

    [Fact]
    public async Task Si_falla_el_reemplazo_se_conserva_el_goce_anterior()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 10), 10m);

        var first = await CreateService(new DateTimeOffset(2026, 2, 2, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false).ProcessAsync();
        Assert.Equal(VacationBukPostingAction.Posted, Assert.Single(first.Items).Action);

        await SeedRequestAsync(RequestId + 1, new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 10), 10m);

        var result = await CreateService(new DateTimeOffset(2026, 2, 10, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false).ProcessAsync();

        var target = Assert.Single(result.Items, item => item.VacationId == RequestId);
        Assert.Equal(VacationBukPostingAction.Review, target.Action);
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row => row.ReversalOfMovementId != null));
        Assert.True(await _db.VacationMovements.AnyAsync(row =>
            row.Type == VacationMovementType.Goce
            && row.State == VacationMovementState.Vigente
            && row.ReversalOfMovementId == null));
    }

    [Fact]
    public async Task Procesa_todas_las_paginas_sin_quedarse_en_los_primeros_ids()
    {
        await SeedAccrualAsync(30m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);
        await SeedRequestAsync(RequestId + 1, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 5), 5m);
        await SeedRequestAsync(RequestId + 2, new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 5), 5m);

        var result = await CreateService(new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false, maxRequests: 1).ProcessAsync();

        Assert.Equal(3, result.Posted);
        Assert.Equal(3, await _db.VacationMovements.CountAsync(row => row.Type == VacationMovementType.Goce));
    }

    [Fact]
    public async Task CalendarDays_inconsistente_va_a_revision_sin_usar_WorkingDays()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 4m);

        var result = await CreateService(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false).ProcessAsync();

        Assert.Equal(VacationBukPostingAction.Review, Assert.Single(result.Items).Action);
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row => row.Type == VacationMovementType.Goce));
    }

    [Fact]
    public async Task Sin_vinculo_resoluble_requiere_revision()
    {
        var employee = await _db.Employees.SingleAsync(row => row.EmployeeId == EmployeeId);
        employee.HireDate = null;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);

        var result = await CreateService(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: false).ProcessAsync();

        Assert.Equal(VacationBukPostingAction.Review, Assert.Single(result.Items).Action);
    }

    [Fact]
    public async Task Movimiento_FIFORepair_se_conserva_en_la_siguiente_sincronizacion()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);
        var clock = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

        await CreateService(clock, enabled: true, dryRun: false).ProcessAsync();

        var movementService = CreateMovementService(clock);
        await movementService.ReasignarGoceAsync(RequestId, new VacationReassignmentInput(
            "Reasignación autorizada de Remuneraciones", "tester", new DateOnly(2026, 3, 1),
            [new VacationReassignmentAllocationInput(VacationMovementBag.Legales, "2026-2027", 5m)]));
        var replacement = await _db.VacationMovements.SingleAsync(row =>
            row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Goce
            && row.State == VacationMovementState.Vigente);
        replacement.PostingKey = $"FIFORepair:20261216:{RequestId}";
        replacement.SourceRecordKey = replacement.PostingKey;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateService(clock, enabled: true, dryRun: false).ProcessAsync();
        var item = Assert.Single(result.Items);
        Assert.Equal(VacationBukPostingAction.Skipped, item.Action);

        _db.ChangeTracker.Clear();
        var goce = Assert.Single(await _db.VacationMovements
            .Where(row => row.EmployeeId == EmployeeId
                          && row.Type == VacationMovementType.Goce
                          && row.State == VacationMovementState.Vigente)
            .ToListAsync());
        Assert.NotNull(goce.PreviousMovementId);
        Assert.StartsWith("FIFORepair:20261216:", goce.PostingKey);
    }

    [Fact]
    public async Task Reasignacion_genera_trazabilidad_y_el_reintento_es_idempotente()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);
        var clock = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        await CreateService(clock, enabled: true, dryRun: false).ProcessAsync();

        var input = new VacationReassignmentInput(
            "Reasignación autorizada", "tester", new DateOnly(2026, 3, 1),
            [new VacationReassignmentAllocationInput(VacationMovementBag.Legales, "2026-2027", 5m)]);
        var movementService = CreateMovementService(clock);
        var first = await movementService.ReasignarGoceAsync(RequestId, input);
        _db.ChangeTracker.Clear();

        var stored = await _db.VacationMovements.AsNoTracking().SingleAsync(row =>
            row.Id == first.MovementId);
        Assert.Equal(-5m, stored.Days);
        Assert.NotNull(stored.PreviousMovementId);
        Assert.StartsWith("ReasignacionGoce:", stored.PostingKey);
        Assert.Equal(VacationMovementSource.Ibr, stored.SourceSystem);
        Assert.StartsWith("ReasignacionGoce:", stored.SourceRecordKey);
        Assert.NotNull(stored.SourceHash);

        var retry = await movementService.ReasignarGoceAsync(RequestId, input);
        Assert.Equal(first.MovementId, retry.MovementId);
        _db.ChangeTracker.Clear();
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Goce
            && row.State == VacationMovementState.Vigente));

        var sync = await CreateService(clock, enabled: true, dryRun: false).ProcessAsync();
        Assert.Equal(VacationBukPostingAction.Skipped, Assert.Single(sync.Items).Action);
        _db.ChangeTracker.Clear();
        Assert.Equal(-5m, await _db.VacationMovements
            .Where(row => row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Goce
                          && row.State == VacationMovementState.Vigente)
            .SumAsync(row => row.Days));
    }

    [Fact]
    public async Task Reasignacion_en_goce_progresivo_conserva_trazabilidad_y_no_duplica()
    {
        await SeedAccrualAsync(20m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 10), 10m);
        var firstClock = new DateTimeOffset(2026, 2, 5, 12, 0, 0, TimeSpan.Zero);
        await CreateService(firstClock, enabled: true, dryRun: false).ProcessAsync();

        var reassigned = await CreateMovementService(firstClock).ReasignarGoceAsync(RequestId,
            new VacationReassignmentInput(
                "Reasignación durante goce progresivo", "tester", new DateOnly(2026, 2, 5),
                [new VacationReassignmentAllocationInput(VacationMovementBag.Legales, "2026-2027", 5m)]));
        _db.ChangeTracker.Clear();
        var reassignedRow = await _db.VacationMovements.AsNoTracking().SingleAsync(row =>
            row.Id == reassigned.MovementId);
        Assert.StartsWith("ReasignacionGoce:", reassignedRow.PostingKey);
        Assert.NotNull(reassignedRow.PreviousMovementId);

        var laterClock = new DateTimeOffset(2026, 2, 7, 12, 0, 0, TimeSpan.Zero);
        var sync = await CreateService(laterClock, enabled: true, dryRun: false).ProcessAsync();
        Assert.Equal(VacationBukPostingAction.Posted, Assert.Single(sync.Items).Action);
        _db.ChangeTracker.Clear();
        Assert.Equal(-7m, await _db.VacationMovements
            .Where(row => row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Goce
                          && row.State == VacationMovementState.Vigente)
            .SumAsync(row => row.Days));
        Assert.True(await _db.VacationMovements.AnyAsync(row =>
            row.ReversalOfMovementId == reassigned.MovementId
            && row.State == VacationMovementState.Vigente));
    }

    [Fact]
    public async Task Solicitud_anulada_tras_reasignacion_manual_revierte_solo_ese_goce()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);
        var clock = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

        await CreateService(clock, enabled: true, dryRun: false).ProcessAsync();
        await CreateMovementService(clock).ReasignarGoceAsync(RequestId, new VacationReassignmentInput(
            "Reasignación autorizada", "tester", new DateOnly(2026, 3, 1),
            [new VacationReassignmentAllocationInput(VacationMovementBag.Legales, "2026-2027", 5m)]));
        _db.ChangeTracker.Clear();

        var request = await _db.VacationRequests.SingleAsync(row => row.VacationId == RequestId);
        request.Status = "cancelled";
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateService(clock, enabled: true, dryRun: false).ProcessAsync();
        Assert.Equal(VacationBukPostingAction.Reversed, Assert.Single(result.Items).Action);

        _db.ChangeTracker.Clear();
        var netGoceAnulado = await _db.VacationMovements
            .Where(row => row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Goce
                          && row.State == VacationMovementState.Vigente)
            .SumAsync(row => row.Days);
        Assert.Equal(0m, netGoceAnulado);
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.EmployeeId == EmployeeId && row.ReversalOfMovementId != null
            && row.State == VacationMovementState.Vigente));
    }

    [Fact]
    public async Task Solicitud_modificada_tras_reasignacion_mantiene_trazabilidad_sin_duplicar()
    {
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);
        var clock = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

        await CreateService(clock, enabled: true, dryRun: false).ProcessAsync();
        var reassigned = await CreateMovementService(clock).ReasignarGoceAsync(RequestId,
            new VacationReassignmentInput(
                "Reasignación autorizada", "tester", new DateOnly(2026, 3, 1),
                [new VacationReassignmentAllocationInput(VacationMovementBag.Legales, "2026-2027", 5m)]));
        _db.ChangeTracker.Clear();

        var request = await _db.VacationRequests.SingleAsync(row => row.VacationId == RequestId);
        request.EndDate = new DateOnly(2026, 2, 7);
        request.CalendarDays = 7m;
        request.WorkingDays = 7m;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateService(clock, enabled: true, dryRun: false).ProcessAsync();
        Assert.Equal(VacationBukPostingAction.Posted, Assert.Single(result.Items).Action);

        _db.ChangeTracker.Clear();
        var netGoce = await _db.VacationMovements
            .Where(row => row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Goce
                          && row.State == VacationMovementState.Vigente)
            .SumAsync(row => row.Days);
        Assert.Equal(-7m, netGoce);
        Assert.True(await _db.VacationMovements.AnyAsync(row =>
            row.ReversalOfMovementId == reassigned.MovementId
            && row.State == VacationMovementState.Vigente));
    }

    [Fact]
    public async Task Reasignacion_A_B_A_distingue_reintento_de_nueva_operacion()
    {
        await SeedAccrualAsync(10m, "2025-2026");
        await SeedAccrualAsync(10m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);
        var clock = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        await CreateService(clock, enabled: true, dryRun: false).ProcessAsync();

        var service = CreateMovementService(clock);
        var allocationA = new VacationReassignmentAllocationInput(
            VacationMovementBag.Legales, "2026-2027", 5m);
        var allocationB = new VacationReassignmentAllocationInput(
            VacationMovementBag.Legales, "2025-2026", 5m);
        var inputA = new VacationReassignmentInput(
            "Reasignacion A", "tester", new DateOnly(2026, 3, 1), [allocationA]);
        var inputB = new VacationReassignmentInput(
            "Reasignacion B", "tester", new DateOnly(2026, 3, 2), [allocationB]);
        var firstA = await service.ReasignarGoceAsync(RequestId, inputA);
        var retryA = await service.ReasignarGoceAsync(RequestId, inputA);
        Assert.Equal(firstA.MovementId, retryA.MovementId);

        var reassignedB = await service.ReasignarGoceAsync(RequestId, inputB);
        var secondA = await service.ReasignarGoceAsync(RequestId, inputA);
        Assert.NotEqual(firstA.MovementId, reassignedB.MovementId);
        Assert.NotEqual(firstA.MovementId, secondA.MovementId);
        Assert.NotEqual(reassignedB.MovementId, secondA.MovementId);

        _db.ChangeTracker.Clear();
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Goce
            && row.State == VacationMovementState.Vigente));
        var keys = await _db.VacationMovements.AsNoTracking()
            .Where(row => row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Goce)
            .Select(row => row.PostingKey)
            .ToListAsync();
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task DryRun_evalua_FIFO_y_reporta_revision_sin_escribir()
    {
        await SeedAccrualAsync(0.4m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 5), 5m);

        var result = await CreateService(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: true).ProcessAsync();

        var item = Assert.Single(result.Items);
        Assert.Equal(VacationBukPostingAction.Review, item.Action);
        Assert.Contains("Faltan", item.Detail);
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row => row.Type == VacationMovementType.Goce));
    }

    [Fact]
    public async Task DryRun_evalua_disponibilidad_contable_y_rechaza_sin_escribir()
    {
        await SeedAccrualAsync(1m, "2026-2027");
        await SeedRequestAsync(RequestId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 1), 1m);
        await SeedRequestAsync(RequestId + 1, new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 1), 1m);

        var result = await CreateService(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero),
            enabled: true, dryRun: true).ProcessAsync();

        var past = Assert.Single(result.Items, item => item.VacationId == RequestId);
        Assert.Equal(VacationBukPostingAction.Review, past.Action);
        Assert.Contains("Disponibilidad insuficiente", past.Detail);
        var future = Assert.Single(result.Items, item => item.VacationId == RequestId + 1);
        Assert.Equal(VacationBukPostingAction.Reserved, future.Action);
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row => row.Type == VacationMovementType.Goce));
    }

    [Fact]
    public async Task Solicitud_pasada_y_futura_corrigen_FIFO_y_no_duplican_al_pasar_a_goce()
    {
        const int pastId = 34350;
        const int futureId = 37584;
        _db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = EmployeeId, Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.Legales, Period = "2025-2026",
                Date = new DateOnly(2026, 11, 30), Days = 30m,
                ReferenceType = VacationMovementReference.Apertura, State = VacationMovementState.Vigente,
                CreatedBy = "opening", CreatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
                VinculoLaboralId = Vinculo, EarningPeriodId = "2025-2026",
                PostingKey = "Opening:test:2025-2026", SourceSystem = VacationMovementSource.Opening,
                OpeningRunId = 847,
            },
            new VacationMovement
            {
                EmployeeId = EmployeeId, Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.Legales, Period = "2022-2023",
                Date = new DateOnly(2026, 11, 30), Days = 30m,
                ReferenceType = VacationMovementReference.Apertura, State = VacationMovementState.Vigente,
                CreatedBy = "opening", CreatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
                VinculoLaboralId = Vinculo, EarningPeriodId = "2022-2023",
                PostingKey = "Opening:test:2022-2023", SourceSystem = VacationMovementSource.Opening,
                OpeningRunId = 847,
            },
            new VacationMovement
            {
                EmployeeId = EmployeeId, Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.Legales, Period = "2022-2023",
                Date = new DateOnly(2026, 11, 30), Days = -30m,
                ReferenceType = VacationMovementReference.Apertura, State = VacationMovementState.Vigente,
                CreatedBy = "opening", CreatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
                VinculoLaboralId = Vinculo, EarningPeriodId = "2022-2023",
                PostingKey = "Opening:test:2022-2023:goce", SourceSystem = VacationMovementSource.Opening,
                OpeningRunId = 847,
            });
        _db.VacationRequests.AddRange(
            new VacationRequest
            {
                VacationId = pastId, EmployeeId = EmployeeId,
                StartDate = new DateOnly(2026, 12, 2), EndDate = new DateOnly(2026, 12, 2),
                CalendarDays = 1m, WorkingDays = 1m, Status = "approved",
                EstadoMapeo = VacationRequestMapeoEstado.Pendiente, RequiereAuditoria = false,
                ApprovedAt = new DateTime(2026, 12, 14),
            },
            new VacationRequest
            {
                VacationId = futureId, EmployeeId = EmployeeId,
                StartDate = new DateOnly(2026, 12, 17), EndDate = new DateOnly(2026, 12, 17),
                CalendarDays = 1m, WorkingDays = 1m, Status = "approved",
                EstadoMapeo = VacationRequestMapeoEstado.Pendiente, RequiereAuditoria = false,
                ApprovedAt = new DateTime(2026, 12, 14),
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var firstClock = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var first = await CreateService(firstClock, enabled: true, dryRun: false, maxRequests: 250).ProcessAsync();
        var past = Assert.Single(first.Items, item => item.VacationId == pastId);
        var future = Assert.Single(first.Items, item => item.VacationId == futureId);
        Assert.Equal(VacationBukPostingAction.Posted, past.Action);
        Assert.Equal(VacationBukPostingAction.Reserved, future.Action);
        Assert.Equal(VacationMovementBag.Legales, Assert.Single(past.Allocations).Bag);
        Assert.Equal("2025-2026", Assert.Single(past.Allocations).Period);

        _db.ChangeTracker.Clear();
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Goce && row.ReferenceId == pastId
            && row.State == VacationMovementState.Vigente));
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Goce && row.ReferenceId == futureId
            && row.State == VacationMovementState.Vigente));
        Assert.Equal(1, await _db.VacationRequestAssignments.CountAsync(row => row.VacationId == pastId));
        Assert.Equal("2025-2026", (await _db.VacationRequestAssignments.AsNoTracking()
            .SingleAsync(row => row.VacationId == pastId)).Period);

        var retry = await CreateService(firstClock, enabled: true, dryRun: false, maxRequests: 250).ProcessAsync();
        var retryPast = Assert.Single(retry.Items, item => item.VacationId == pastId);
        Assert.True(retryPast.Action == VacationBukPostingAction.Skipped, retryPast.Detail);
        Assert.Equal(VacationBukPostingAction.Reserved,
            Assert.Single(retry.Items, item => item.VacationId == futureId).Action);
        _db.ChangeTracker.Clear();
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Goce && row.ReferenceId == pastId
            && row.State == VacationMovementState.Vigente));
        Assert.Equal(1, await _db.VacationRequestAssignments.CountAsync(row => row.VacationId == pastId));

        var futureClock = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        var second = await CreateService(futureClock, enabled: true, dryRun: false, maxRequests: 250).ProcessAsync();
        Assert.Equal(VacationBukPostingAction.Skipped,
            Assert.Single(second.Items, item => item.VacationId == pastId).Action);
        var futurePosted = Assert.Single(second.Items, item => item.VacationId == futureId);
        Assert.Equal(VacationBukPostingAction.Posted, futurePosted.Action);
        Assert.Equal("2025-2026", Assert.Single(futurePosted.Allocations).Period);

        _db.ChangeTracker.Clear();
        Assert.Equal(1, await _db.VacationMovements.CountAsync(row =>
            row.Type == VacationMovementType.Goce && row.ReferenceId == futureId
            && row.State == VacationMovementState.Vigente));
        Assert.Equal(1, await _db.VacationRequestAssignments.CountAsync(row => row.VacationId == futureId));
        Assert.Equal(-2m, await _db.VacationMovements
            .Where(row => row.Type == VacationMovementType.Goce
                          && row.State == VacationMovementState.Vigente
                          && row.ReferenceId != null
                          && (row.ReferenceId == pastId || row.ReferenceId == futureId))
            .SumAsync(row => row.Days));

        var finalRetry = await CreateService(futureClock, enabled: true, dryRun: false, maxRequests: 250).ProcessAsync();
        Assert.Equal(VacationBukPostingAction.Skipped,
            Assert.Single(finalRetry.Items, item => item.VacationId == pastId).Action);
        Assert.Equal(VacationBukPostingAction.Skipped,
            Assert.Single(finalRetry.Items, item => item.VacationId == futureId).Action);
    }

    private async Task SeedAccrualAsync(decimal days, string period)
    {
        var service = CreateMovementService(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        await service.RegistrarDevengoAsync(new VacationAccrualInput(
            EmployeeId, days, VacationMovementBag.Legales, period, new DateOnly(2026, 1, 1),
            VinculoLaboralId: Vinculo,
            EarningPeriodId: period,
            PostingKey: $"Accrual:buk:{days}:{period}"));
        _db.ChangeTracker.Clear();
    }

    private async Task SeedRequestAsync(int id, DateOnly start, DateOnly end, decimal days)
    {
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = id,
            EmployeeId = EmployeeId,
            StartDate = start,
            EndDate = end,
            CalendarDays = days,
            WorkingDays = days,
            Status = "approved",
            RequestedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private VacationMovementService CreateMovementService(DateTimeOffset now) =>
        new(new TestDbContextFactory(_options), new AllowAllWriteGuard(), new FixedClock(now));

    private BukVacationLedgerPostingService CreateService(
        DateTimeOffset now,
        bool enabled,
        bool dryRun,
        int maxRequests = 50)
    {
        var clock = new FixedClock(now);
        var factory = new TestDbContextFactory(_options);
        return new BukVacationLedgerPostingService(
            factory,
            new VacationFifoProposalService(factory, _configuration, clock),
            new VacationMovementService(factory, new AllowAllWriteGuard(), clock),
            clock,
            Options.Create(new VacationBukLedgerOptions
            {
                Enabled = enabled,
                DryRun = dryRun,
                MaxRequests = maxRequests,
            }));
    }
}
