using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Ibr.Tests;

/// <summary>
/// Propuesta FIFO de solo lectura: switch por fecha de activación, corte de apertura, reasignadas
/// excluidas, y casos Solapada / DiasInconsistentes. No escribe en BD.
/// </summary>
public sealed class VacationFifoProposalServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 15, 0, 0, TimeSpan.Zero);

    private const int ErickId = 10;
    private const int MinayaId = 11;
    private const int SolapadaId = 12;
    private const int InconsistenteId = 13;
    private const int ReasignadaId = 14;

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private DbContextOptions<IbrDbContext> _options = null!;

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
            Employee(ErickId, "Erick Escalante", "70027162"),
            Employee(MinayaId, "Jorge Minaya", "44440374"),
            Employee(SolapadaId, "Solapada", "30000001"),
            Employee(InconsistenteId, "Inconsistente", "30000002"),
            Employee(ReasignadaId, "Reasignada", "30000003"));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Switch_de_orden_aplica_solo_a_solicitudes_posteriores_a_la_activacion()
    {
        _db.VacationMovements.AddRange(
            Movement(ErickId, VacationMovementType.Devengo, VacationMovementBag.Legales, "2025-2026",
                10m, D(2026, 1, 1)),
            Movement(ErickId, VacationMovementType.Devengo, VacationMovementBag.LegalesVencidas, "2024-2025",
                5m, D(2025, 1, 1)));
        _db.VacationRequests.AddRange(
            Request(1, ErickId, D(2026, 5, 1), 1m),
            Request(2, ErickId, D(2026, 7, 1), 1m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var service = CreateProposal(priorizarLegales: true, activation: D(2026, 6, 1));
        var result = await service.ProposeAsync(ErickId);

        Assert.Equal(VacationOrderMode.LegalesPrimero, result.DefaultOrderMode);
        var before = result.Solicitudes.Single(item => item.VacationId == 1);
        var after = result.Solicitudes.Single(item => item.VacationId == 2);
        Assert.Equal(VacationOrderMode.VencidasPrimero, before.OrderMode);
        Assert.Equal(VacationMovementBag.LegalesVencidas, before.Assignments[0].Bag);
        Assert.Equal(VacationOrderMode.LegalesPrimero, after.OrderMode);
        Assert.Equal(VacationMovementBag.Legales, after.Assignments[0].Bag);
    }

    [Fact]
    public async Task Solicitud_con_Goce_reasignado_nunca_se_reprocesa()
    {
        var devengo = Movement(ErickId, VacationMovementType.Devengo, VacationMovementBag.Legales,
            "2025-2026", 10m, D(2026, 1, 1));
        _db.VacationMovements.Add(devengo);
        await _db.SaveChangesAsync();

        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = ErickId,
            Type = VacationMovementType.Goce,
            Bag = VacationMovementBag.Legales,
            Period = "2025-2026",
            Date = D(2026, 2, 1),
            Days = -5m,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = 50,
            State = VacationMovementState.Vigente,
            PreviousMovementId = devengo.Id,
            CreatedAt = Now.UtcDateTime,
        });
        _db.VacationRequests.Add(Request(50, ErickId, D(2026, 2, 1), 5m, D(2026, 2, 5)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var service = CreateProposal(priorizarLegales: true, activation: D(2025, 1, 1));
        var result = await service.ProposeAsync(ErickId);

        Assert.DoesNotContain(result.Solicitudes, item => item.VacationId == 50);
        Assert.Contains(result.Casos, item => item.VacationId == 50
                                              && item.Kind == VacationProposalCaseKind.Reasignada);
    }

    [Fact]
    public async Task Apertura_evita_doble_descuento_e_ignora_historicas()
    {
        var opener = Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
            "apertura", 30m, D(2026, 1, 1));
        opener.ReferenceType = "Apertura";
        opener.ReferenceId = 1;
        _db.VacationMovements.Add(opener);
        _db.VacationRequests.AddRange(
            Request(60, ErickId, D(2025, 12, 1), 5m, D(2025, 12, 5)),
            Request(61, ErickId, D(2025, 12, 30), 4m, D(2026, 1, 2)),
            Request(62, ErickId, D(2026, 2, 1), 1m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var service = CreateProposal();
        var result = await service.ProposeAsync(ErickId);

        Assert.Equal(D(2026, 1, 1), result.AperturaCutoff);
        Assert.DoesNotContain(result.Solicitudes, item => item.VacationId == 60);
        Assert.DoesNotContain(result.Casos, item => item.VacationId == 60);
        Assert.Contains(result.Casos, item => item.VacationId == 61
                                              && item.Kind == VacationProposalCaseKind.CruzaCorteApertura);
        Assert.Contains(result.Solicitudes, item => item.VacationId == 62);

        var legales = result.Bolsas.Single(bag => bag.Bag == VacationMovementBag.Legales);
        Assert.Equal(29m, legales.Days);
    }

    [Fact]
    public async Task EsAcumulada_no_altera_el_saldo()
    {
        var movementService = new VacationMovementService(
            new TestDbContextFactory(_options), new AllowAllWriteGuard(), new FixedClock(Now));

        _db.VacationMovements.AddRange(
            Movement(ErickId, VacationMovementType.Vencimiento, VacationMovementBag.Legales, "2024-2025",
                -5m, D(2025, 1, 1)),
            Movement(ErickId, VacationMovementType.Vencimiento, VacationMovementBag.LegalesVencidas, "2024-2025",
                5m, D(2025, 1, 1)));
        await _db.SaveChangesAsync();

        var vencida = await _db.VacationMovements.AsNoTracking()
            .SingleAsync(item => item.Bag == VacationMovementBag.LegalesVencidas);
        var before = await movementService.GetBalanceAsync(ErickId);

        await movementService.MarcarAcumuladaAsync(vencida.Id,
            new VacationAccumulatedInput(true, "Convenio vigente", "tester"));

        var after = await movementService.GetBalanceAsync(ErickId);
        var marked = await _db.VacationMovements.AsNoTracking().SingleAsync(item => item.Id == vencida.Id);
        var audits = await _db.VacationMovementAudits.AsNoTracking().CountAsync();

        Assert.True(marked.EsAcumulada);
        Assert.Equal(before.Total, after.Total);
        Assert.Equal(0, audits);
        Assert.Equal(
            before.Lines.Single(line => line.Bag == VacationMovementBag.LegalesVencidas).Days,
            after.Lines.Single(line => line.Bag == VacationMovementBag.LegalesVencidas).Days);
    }

    [Fact]
    public async Task Solapadas_y_DiasInconsistentes_se_reportan_como_casos()
    {
        _db.VacationRequests.AddRange(
            Request(70, SolapadaId, D(2026, 3, 1), 5m, D(2026, 3, 5)),
            Request(71, SolapadaId, D(2026, 3, 4), 5m, D(2026, 3, 8)),
            Request(72, InconsistenteId, D(2026, 3, 1), 4m, D(2026, 3, 5)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var service = CreateProposal();
        var overlap = await service.ProposeAsync(SolapadaId);
        var inconsistent = await service.ProposeAsync(InconsistenteId);

        Assert.Empty(overlap.Solicitudes);
        Assert.Equal(2, overlap.Casos.Count(item => item.Kind == VacationProposalCaseKind.Solapada));
        Assert.Contains(inconsistent.Casos, item => item.VacationId == 72
                                                    && item.Kind == VacationProposalCaseKind.DiasInconsistentes);
    }

    [Fact]
    public async Task Propuesta_FIFO_divide_el_dia_al_agotar_el_derecho_proporcional()
    {
        var start = D(2026, 12, 1);
        _db.VacationMovements.AddRange(
            Movement(MinayaId, VacationMovementType.Devengo, VacationMovementBag.Legales,
                "2025-2026", 29.4167m, D(2026, 1, 1)),
            Movement(MinayaId, VacationMovementType.Goce, VacationMovementBag.Legales,
                "2025-2026", -5m, D(2026, 2, 1)),
            Movement(MinayaId, VacationMovementType.Devengo, VacationMovementBag.Legales,
                "2026-2027", 10m, D(2026, 11, 1)));
        _db.VacationRequests.Add(Request(80, MinayaId, start, 27m, start.AddDays(26)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(MinayaId);
        var allocations = result.Solicitudes.Single(item => item.VacationId == 80).Assignments;

        Assert.Equal(24.4167m, allocations.Where(item => item.Period == "2025-2026").Sum(item => item.Days));
        Assert.Equal(2.5833m, allocations.Where(item => item.Period == "2026-2027").Sum(item => item.Days));
        Assert.Equal(27.0000m, allocations.Sum(item => item.Days));
        var boundaryDay = start.AddDays(24);
        Assert.Contains(allocations, item => item.Period == "2025-2026" && item.To == boundaryDay);
        Assert.Contains(allocations, item => item.Period == "2026-2027" && item.From == boundaryDay);
        Assert.All(allocations, item => Assert.True(item.Days > 0m));
    }

    [Fact]
    public async Task Propuesta_FIFO_consume_remanentes_de_tres_bolsas_sin_sobreasignar()
    {
        _db.VacationMovements.AddRange(
            Movement(MinayaId, VacationMovementType.Devengo, VacationMovementBag.Legales,
                "2025-2026", 0.4167m, D(2026, 1, 1)),
            Movement(MinayaId, VacationMovementType.Devengo, VacationMovementBag.LegalesVencidas,
                "2024-2025", 0.3332m, D(2026, 1, 2)),
            Movement(MinayaId, VacationMovementType.Devengo, VacationMovementBag.Truncas,
                "2026-2027", 0.2501m, D(2026, 1, 3)));
        _db.VacationRequests.Add(Request(81, MinayaId, D(2026, 12, 1), 1m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(MinayaId);
        var allocations = result.Solicitudes.Single(item => item.VacationId == 81).Assignments;

        Assert.Equal(1m, allocations.Sum(item => item.Days));
        Assert.Equal(0.3332m, allocations.Where(item => item.Bag == VacationMovementBag.LegalesVencidas).Sum(item => item.Days));
        Assert.Equal(0.4167m, allocations.Where(item => item.Bag == VacationMovementBag.Legales).Sum(item => item.Days));
        Assert.Equal(0.2501m, allocations.Where(item => item.Bag == VacationMovementBag.Truncas).Sum(item => item.Days));
    }

    [Fact]
    public async Task Propuesta_FIFO_preserva_residual_de_una_diezmilesima_entre_solicitudes()
    {
        _db.VacationMovements.AddRange(
            Movement(MinayaId, VacationMovementType.Devengo, VacationMovementBag.Legales,
                "2025-2026", 1.0001m, D(2026, 1, 1)),
            Movement(MinayaId, VacationMovementType.Devengo, VacationMovementBag.Legales,
                "2026-2027", 2m, D(2026, 2, 1)));
        _db.VacationRequests.AddRange(
            Request(82, MinayaId, D(2026, 12, 1), 1m),
            Request(83, MinayaId, D(2026, 12, 2), 1m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(MinayaId);
        var second = result.Solicitudes.Single(item => item.VacationId == 83).Assignments;

        Assert.Equal(0.0001m, second.Where(item => item.Period == "2025-2026").Sum(item => item.Days));
        Assert.Equal(0.9999m, second.Where(item => item.Period == "2026-2027").Sum(item => item.Days));
        Assert.Equal(1m, second.Sum(item => item.Days));
    }

    [Fact]
    public async Task Propuesta_FIFO_informa_insuficiencia_sin_inventar_derechos()
    {
        _db.VacationMovements.Add(Movement(MinayaId, VacationMovementType.Devengo,
            VacationMovementBag.Legales, "2025-2026", 0.4m, D(2026, 1, 1)));
        _db.VacationRequests.Add(Request(84, MinayaId, D(2026, 12, 1), 1m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(MinayaId);
        var proposal = result.Solicitudes.Single(item => item.VacationId == 84);

        Assert.Equal(0.4m, proposal.Assignments.Sum(item => item.Days));
        Assert.Contains(result.Casos, item => item.VacationId == 84
                                              && item.Kind == VacationProposalCaseKind.SinSaldo
                                              && item.Days == 0.6m);
    }

    [Fact]
    public async Task Propuesta_FIFO_no_consumo_lotes_vencidos_en_la_fecha_de_la_solicitud()
    {
        _db.VacationMovements.AddRange(
            Movement(MinayaId, VacationMovementType.Devengo, VacationMovementBag.Legales,
                "2024-2025", 5m, D(2025, 1, 1)),
            Movement(MinayaId, VacationMovementType.Devengo, VacationMovementBag.Legales,
                "2026-2027", 1m, D(2026, 11, 1)));
        _db.VacationRequests.Add(Request(85, MinayaId, D(2026, 12, 1), 1m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(MinayaId);
        var allocation = result.Solicitudes.Single(item => item.VacationId == 85).Assignments.Single();

        Assert.Equal("2026-2027", allocation.Period);
        Assert.Equal(1m, allocation.Days);
    }

    private VacationFifoProposalService CreateProposal(
        bool priorizarLegales = false,
        DateOnly? activation = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Vacaciones:PriorizarLegales"] = priorizarLegales ? "true" : "false",
            ["Vacaciones:PriorizarLegalesActivadoEl"] = activation?.ToString("yyyy-MM-dd")
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new VacationFifoProposalService(
            new TestDbContextFactory(_options), configuration, new FixedClock(Now));
    }

    private static Employee Employee(
        int id,
        string fullName,
        string document,
        DateOnly? hireDate = null) => new()
    {
        EmployeeId = id,
        CompanyId = 2,
        FullName = fullName,
        Email = $"{id}@example.test",
        DocumentType = "dni",
        DocumentNumber = document,
        HireDate = hireDate ?? D(2020, 1, 1),
        Status = "activo"
    };

    private static VacationRequest Request(
        int id,
        int employeeId,
        DateOnly start,
        decimal days,
        DateOnly? end = null) => new()
    {
        VacationId = id,
        EmployeeId = employeeId,
        StartDate = start,
        EndDate = end ?? start,
        CalendarDays = days,
        WorkingDays = days,
        Status = "approved",
        RequestedAt = Now.UtcDateTime
    };

    private static VacationMovement Movement(
        int employeeId,
        string type,
        string bag,
        string period,
        decimal days,
        DateOnly date) => new()
    {
        EmployeeId = employeeId,
        Type = type,
        Bag = bag,
        Period = period,
        Date = date,
        Days = days,
        State = VacationMovementState.Vigente,
        CreatedAt = Now.UtcDateTime,
    };

    private static DateOnly D(int year, int month, int day) => new(year, month, day);
}
