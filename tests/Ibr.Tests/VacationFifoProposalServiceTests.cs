using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using System.Data.Common;
using Xunit.Abstractions;

namespace Ibr.Tests;

/// <summary>
/// Propuesta FIFO de solo lectura: switch por fecha de activaciÃ³n, corte de apertura, reasignadas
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
    private readonly CountingCommandInterceptor _interceptor = new();
    private readonly ITestOutputHelper _output;

    public VacationFifoProposalServiceTests(ITestOutputHelper output) => _output = output;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(_interceptor)
            .Options;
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

        Assert.True(marked.EsAcumulada);
        Assert.Equal(before.Total, after.Total);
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

    [Fact]
    public async Task Carry_consume_primero_las_vencidas_disponibles()
    {
        _db.IndicatorPolicies.Add(new IndicatorPolicyMonth
        {
            EffectiveFrom = D(2026, 1, 1), Policy = IndicatorPolicyCode.Carry, CreatedAt = Now.UtcDateTime,
        });
        _db.VacationMovements.AddRange(
            Movement(ErickId, VacationMovementType.Devengo, VacationMovementBag.LegalesVencidas,
                "2024-2025", 10m, D(2025, 1, 1)),
            Movement(ErickId, VacationMovementType.Devengo, VacationMovementBag.Legales,
                "2025-2026", 30m, D(2026, 1, 1)));
        _db.VacationRequests.Add(Request(200, ErickId, D(2026, 12, 4), 3m, D(2026, 12, 6)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(ErickId);

        var allocation = result.Solicitudes.Single(item => item.VacationId == 200).Assignments.Single();
        Assert.Equal(VacationMovementBag.LegalesVencidas, allocation.Bag);
        Assert.Equal(3m, allocation.Days);
    }

    [Fact]
    public async Task Freeze_preserva_las_vencidas_congeladas_y_consume_ganadas()
    {
        _db.IndicatorPolicies.Add(new IndicatorPolicyMonth
        {
            EffectiveFrom = D(2026, 1, 1), Policy = IndicatorPolicyCode.Freeze, CreatedAt = Now.UtcDateTime,
        });
        _db.VacationMovements.AddRange(
            Movement(ErickId, VacationMovementType.Devengo, VacationMovementBag.LegalesVencidas,
                "2024-2025", 20m, D(2025, 1, 1)),
            Movement(ErickId, VacationMovementType.Devengo, VacationMovementBag.Legales,
                "2025-2026", 30m, D(2026, 1, 1)));
        _db.VacationRequests.Add(Request(201, ErickId, D(2026, 12, 7), 7m, D(2026, 12, 13)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(ErickId);

        var allocation = result.Solicitudes.Single(item => item.VacationId == 201).Assignments.Single();
        Assert.Equal(VacationMovementBag.Legales, allocation.Bag);
        Assert.Equal(7m, allocation.Days);
        Assert.Equal(20m, result.Bolsas.Single(bag => bag.Bag == VacationMovementBag.LegalesVencidas).Days);
    }

    [Fact]
    public async Task Confianza_historica_de_otro_periodo_no_bloquea_la_solicitud_actual()
    {
        _db.IndicatorPolicies.Add(new IndicatorPolicyMonth
        {
            EffectiveFrom = D(2026, 1, 1), Policy = IndicatorPolicyCode.Carry, CreatedAt = Now.UtcDateTime,
        });
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = ErickId, Period = "2024-2025", BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m, PendingBalance = 30m, IsCurrent = true,
            Confidence = VacationOpeningReviewPolicy.LowConfidence, CalculatedAt = Now.UtcDateTime,
        });
        _db.VacationMovements.Add(
            Movement(ErickId, VacationMovementType.Devengo, VacationMovementBag.Legales,
                "2025-2026", 30m, D(2026, 1, 1)));
        _db.VacationRequests.Add(Request(202, ErickId, D(2026, 12, 4), 3m, D(2026, 12, 6)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(ErickId);

        Assert.Contains(result.Solicitudes, item => item.VacationId == 202);
        Assert.DoesNotContain(result.Casos, item => item.Kind == VacationProposalCaseKind.ConfianzaBaja);
    }

    [Fact]
    public async Task Incidencia_concreta_en_otro_periodo_no_congela_el_expediente_completo()
    {
        _db.IndicatorPolicies.Add(new IndicatorPolicyMonth
        {
            EffectiveFrom = D(2026, 1, 1), Policy = IndicatorPolicyCode.Carry, CreatedAt = Now.UtcDateTime,
        });
        var review = Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
            "2024-2025", 1m, D(2025, 1, 1));
        review.ReviewState = VacationOpeningReviewPolicy.ReviewState;
        _db.VacationMovements.AddRange(
            review,
            Movement(ErickId, VacationMovementType.Devengo, VacationMovementBag.Legales,
                "2025-2026", 30m, D(2026, 1, 1)));
        _db.VacationRequests.Add(Request(203, ErickId, D(2026, 12, 4), 3m, D(2026, 12, 6)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(ErickId);

        Assert.Contains(result.Solicitudes, item => item.VacationId == 203);
    }

    [Fact]
    public async Task Freeze_usa_adelanto_sobre_el_devengo_sin_doble_descuento()
    {
        const int employeeId = 20;
        var hireDate = D(2026, 1, 1);
        var vinculo = $"BUK:{employeeId}:{hireDate:yyyy-MM-dd}";
        _db.Employees.Add(Employee(employeeId, "Adelanto Freeze", "30000020", hireDate));
        _db.IndicatorPolicies.Add(new IndicatorPolicyMonth
        {
            EffectiveFrom = D(2026, 1, 1), Policy = IndicatorPolicyCode.Freeze, CreatedAt = Now.UtcDateTime,
        });
        var congeladas = Movement(employeeId, VacationMovementType.Devengo, VacationMovementBag.LegalesVencidas,
            "2025-2026", 20m, D(2025, 1, 1));
        congeladas.VinculoLaboralId = vinculo;
        congeladas.EarningPeriodId = "2025-2026";
        var truncas = Movement(employeeId, VacationMovementType.Truncas, VacationMovementBag.Truncas,
            "2026-2027", 5m, D(2026, 7, 1));
        truncas.VinculoLaboralId = vinculo;
        truncas.EarningPeriodId = "2026-2027";
        _db.VacationMovements.AddRange(congeladas, truncas);
        _db.VacationRequests.Add(Request(300, employeeId, D(2026, 12, 4), 3m, D(2026, 12, 6)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(employeeId);
        var proposal = result.Solicitudes.Single(item => item.VacationId == 300);
        var adelanto = Assert.Single(proposal.Assignments);
        Assert.Equal(VacationMovementBag.Adelantada, adelanto.Bag);
        Assert.Equal(3m, adelanto.Days);
        Assert.Equal(VacationProposalStatus.Completa, proposal.Status);
        Assert.Equal(5m, result.Bolsas.Single(bag => bag.Bag == VacationMovementBag.Truncas).Days);
        Assert.Equal(20m, result.Bolsas.Single(bag => bag.Bag == VacationMovementBag.LegalesVencidas).Days);
        Assert.Contains(result.Casos, item => item.VacationId == 300
                                              && item.Kind == VacationProposalCaseKind.AdelantoSugerido);

        // Persistencia real del goce con la asignaciÃ³n de adelanto y reproyecciÃ³n oficial.
        var clock = new FixedClock(Now);
        var movementService = new VacationMovementService(
            new TestDbContextFactory(_options), new AllowAllWriteGuard(), clock);
        await movementService.RegistrarGoceAsignadoAsync(new VacationAssignedGoceInput(
            employeeId, 300, D(2026, 12, 4), vinculo, "2026-2027", "Buk:Adelanto:300", 3m,
            [new VacationAssignedGoceAllocation(VacationMovementBag.Adelantada, "2026-2027", 3m)]));
        _db.ChangeTracker.Clear();

        await using (var projectDb = new IbrDbContext(_options))
        {
            await VacationOfficialLedgerProjection.SynchronizeAsync(
                projectDb, [employeeId], clock.PeruToday(), clock);
        }

        _db.ChangeTracker.Clear();
        var legales = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == employeeId && row.IsCurrent && row.Period == "2026-2027"
            && row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(5m, legales.TruncatedDays);
        Assert.Equal(3m, legales.AdvancedDays);
        Assert.Equal(2m, decimal.Round(legales.PendingBalance, 4));
        var vencidas = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == employeeId && row.IsCurrent && row.Period == "2025-2026"
            && row.BagType == VacationLedgerCategory.LegalesVencidas);
        Assert.Equal(20m, decimal.Round(vencidas.PendingBalance, 4));
    }

    [Fact]
    public async Task Revision_heredada_de_apertura_por_confianza_Baja_no_bloquea_la_operacion()
    {
        _db.IndicatorPolicies.Add(new IndicatorPolicyMonth
        {
            EffectiveFrom = D(2026, 1, 1), Policy = IndicatorPolicyCode.Carry, CreatedAt = Now.UtcDateTime,
        });
        var inherited = Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
            "2026-2027", 30m, D(2026, 1, 1));
        inherited.ReferenceType = VacationMovementReference.Apertura;
        inherited.SourceSystem = VacationMovementSource.Opening;
        inherited.Confidence = VacationOpeningReviewPolicy.LowConfidence;
        inherited.ReviewState = VacationOpeningReviewPolicy.ReviewState;
        _db.VacationMovements.Add(inherited);
        _db.VacationRequests.Add(Request(204, ErickId, D(2026, 12, 4), 3m, D(2026, 12, 6)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(ErickId);

        Assert.Contains(result.Solicitudes, item => item.VacationId == 204);
        Assert.DoesNotContain(result.Casos, item => item.Kind == VacationProposalCaseKind.ConfianzaBaja);
    }

    [Fact]
    public async Task Revision_concreta_no_heredada_si_bloquea_el_periodo()
    {
        _db.IndicatorPolicies.Add(new IndicatorPolicyMonth
        {
            EffectiveFrom = D(2026, 1, 1), Policy = IndicatorPolicyCode.Carry, CreatedAt = Now.UtcDateTime,
        });
        var concrete = Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
            "2026-2027", 30m, D(2026, 1, 1));
        concrete.SourceSystem = VacationMovementSource.Ibr;
        concrete.ReviewState = VacationOpeningReviewPolicy.ReviewState;
        _db.VacationMovements.Add(concrete);
        _db.VacationRequests.Add(Request(205, ErickId, D(2026, 12, 4), 3m, D(2026, 12, 6)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(ErickId);

        Assert.DoesNotContain(result.Solicitudes, item => item.VacationId == 205);
        Assert.Contains(result.Casos, item => item.VacationId == 205
                                              && item.Kind == VacationProposalCaseKind.ConfianzaBaja);
    }

    [Fact]
    public async Task Revision_concreta_bloquea_solo_su_periodo_y_reutiliza_una_sola_consulta()
    {
        _db.IndicatorPolicies.Add(new IndicatorPolicyMonth
        {
            EffectiveFrom = D(2026, 1, 1), Policy = IndicatorPolicyCode.Carry, CreatedAt = Now.UtcDateTime,
        });
        var review = Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
            "2026-2027", 30m, D(2026, 1, 1));
        review.SourceSystem = VacationMovementSource.Ibr;
        review.ReviewState = VacationOpeningReviewPolicy.ReviewState;
        _db.VacationMovements.Add(review);
        _db.VacationMovements.Add(Movement(ErickId, VacationMovementType.Devengo, VacationMovementBag.Legales,
            "2025-2026", 30m, D(2025, 1, 1)));
        _db.VacationRequests.AddRange(
            Request(206, ErickId, D(2026, 12, 4), 3m, D(2026, 12, 6)),
            Request(207, ErickId, D(2025, 6, 2), 3m, D(2025, 6, 4)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _interceptor.Reset();
        var result = await CreateProposal().ProposeAsync(ErickId);

        Assert.DoesNotContain(result.Solicitudes, item => item.VacationId == 206);
        Assert.Contains(result.Casos, item => item.VacationId == 206
                                              && item.Kind == VacationProposalCaseKind.ConfianzaBaja);
        Assert.Contains(result.Solicitudes, item => item.VacationId == 207);
        Assert.DoesNotContain(result.Casos, item => item.VacationId == 207
                                                    && item.Kind == VacationProposalCaseKind.ConfianzaBaja);
        // Dos solicitudes con período, una sola consulta de revisiones.
        Assert.Equal(1, _interceptor.CountReviewScopeQueries());
    }

    [Fact]
    public async Task Revision_agrupada_respeta_el_alcance_por_vinculo()
    {
        var review = Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
            "2026-2027", 30m, D(2026, 1, 1));
        review.SourceSystem = VacationMovementSource.Ibr;
        review.ReviewState = VacationOpeningReviewPolicy.ReviewState;
        review.VinculoLaboralId = "V1";
        _db.VacationMovements.Add(review);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        await using var db = new IbrDbContext(_options);
        var scopes = await VacationOpeningReviewPolicy.GetPendingReviewScopesAsync(db, ErickId);

        Assert.True(VacationOpeningReviewPolicy.MatchesPendingReviewScope(scopes, "V1", "2026-2027"));
        Assert.False(VacationOpeningReviewPolicy.MatchesPendingReviewScope(scopes, "V2", "2026-2027"));

        // Equivalencia con la validación anterior por período/vínculo.
        Assert.True(await VacationOpeningReviewPolicy.HasPendingReviewAsync(db, ErickId, "V1", "2026-2027"));
        Assert.False(await VacationOpeningReviewPolicy.HasPendingReviewAsync(db, ErickId, "V2", "2026-2027"));
    }

    [Fact]
    public async Task Reservas_de_equipo_cargan_insumos_FIFO_y_politica_en_lote()
    {
        const int secondEmployeeId = 15;
        _db.Employees.Add(Employee(secondEmployeeId, "Reserva en lote", "30000015"));
        _db.VacationMovements.AddRange(
            Movement(ErickId, VacationMovementType.Devengo, VacationMovementBag.Legales, "2025-2026", 30m, D(2026, 1, 1)),
            Movement(secondEmployeeId, VacationMovementType.Devengo, VacationMovementBag.Legales, "2025-2026", 30m, D(2026, 1, 1)));
        _db.VacationRequests.AddRange(
            Request(900, ErickId, D(2026, 12, 4), 3m, D(2026, 12, 6)),
            Request(901, secondEmployeeId, D(2026, 12, 7), 3m, D(2026, 12, 9)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        _interceptor.Reset();

        await using var db = new IbrDbContext(_options);
        var reservations = await VacationReservationBuilder.BuildAsync(db, [ErickId, secondEmployeeId], D(2026, 11, 23));

        Assert.Equal(2, reservations.Select(row => row.VacationId).Distinct().Count());
        Assert.All(reservations, row => Assert.Equal(VacationMovementBag.Legales, row.Bag));
        Assert.Equal(1, _interceptor.CountReviewScopeQueries());
        Assert.InRange(_interceptor.CountCommands(), 1, 12);
    }

    [Fact]
    public async Task Benchmark_sintetico_compara_consultas_FIFO_individuales_y_batch()
    {
        const int firstId = 1000;
        var benchmarkEmployees = Enumerable.Range(firstId, 300).ToArray();
        _db.Employees.AddRange(benchmarkEmployees.Select(id => Employee(id, $"Bench {id}", $"{id:00000000}")));
        _db.VacationMovements.AddRange(benchmarkEmployees.Select(id => Movement(
            id, VacationMovementType.Devengo, VacationMovementBag.Legales, "2025-2026", 30m, D(2026, 1, 1))));
        _db.VacationRequests.AddRange(benchmarkEmployees.Select(id => Request(
            2000 + id, id, D(2026, 12, 4), 3m, D(2026, 12, 6))));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        await CreateProposal().ProposeAsync(benchmarkEmployees[0]);
        await using (var warmDb = new IbrDbContext(_options))
            await VacationReservationBuilder.BuildAsync(warmDb, [benchmarkEmployees[0]], D(2026, 11, 23));

        foreach (var count in new[] { 14, 68, 150, 300 })
        {
            var ids = benchmarkEmployees.Take(count).ToArray();
            _interceptor.Reset();
            var beforeTimer = System.Diagnostics.Stopwatch.StartNew();
            await using (var legacyDb = new IbrDbContext(_options))
            {
                await legacyDb.Employees.AsNoTracking().Where(employee => ids.Contains(employee.EmployeeId)).ToListAsync();
                await legacyDb.EmployeePeriods.AsNoTracking().Where(period => ids.Contains(period.EmployeeId)).ToListAsync();
                await legacyDb.VacationMovements.AsNoTracking()
                    .Where(movement => ids.Contains(movement.EmployeeId)
                                       && movement.Type == VacationMovementType.Goce
                                       && movement.ReferenceType == VacationMovementReference.Solicitud
                                       && movement.ReferenceId != null
                                       && movement.State == VacationMovementState.Vigente)
                    .Select(movement => new { movement.Id, movement.ReferenceId, movement.Days, movement.ReversalOfMovementId })
                    .ToListAsync();
                await legacyDb.VacationRequests.AsNoTracking()
                    .Where(request => ids.Contains(request.EmployeeId)
                                      && request.Status == "approved"
                                      && request.RequiereAuditoria != true
                                      && request.EndDate >= D(2026, 11, 23))
                    .ToListAsync();
                await VacationEffectiveAssignments.LoadAsync(legacyDb, ids, goceOnly: true);
            }
            foreach (var id in ids)
                await CreateProposal().ProposeAsync(id);
            var beforeCommands = _interceptor.CountCommands();
            var beforeSqlMilliseconds = _interceptor.SqlMilliseconds;
            var beforeMilliseconds = beforeTimer.ElapsedMilliseconds;

            _interceptor.Reset();
            var afterTimer = System.Diagnostics.Stopwatch.StartNew();
            await using var db = new IbrDbContext(_options);
            var reservations = await VacationReservationBuilder.BuildAsync(db, ids, D(2026, 11, 23));
            var afterCommands = _interceptor.CountCommands();
            var afterSqlMilliseconds = _interceptor.SqlMilliseconds;
            var afterMilliseconds = afterTimer.ElapsedMilliseconds;

            Assert.Equal(count, reservations.Select(row => row.VacationId).Distinct().Count());
            Assert.True(afterCommands < beforeCommands, $"Batch should use fewer SQL commands: {count} employees, {beforeCommands} individual vs {afterCommands} batch.");
            _output.WriteLine($"{count} colaboradores | individual={beforeCommands} SQL / SQL={beforeSqlMilliseconds:0.00} ms / total={beforeMilliseconds} ms | batch={afterCommands} SQL / SQL={afterSqlMilliseconds:0.00} ms / total={afterMilliseconds} ms");
        }
    }

    [Fact]
    public async Task Propuesta_FIFO_consume_negativos_solo_en_su_periodo_y_no_genera_lote_agotado()
    {
        _db.VacationMovements.AddRange(
            Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2025-2026", 30m, D(2026, 11, 30)),
            Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2022-2023", 30m, D(2026, 11, 30)),
            Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2022-2023", -30m, D(2026, 11, 30)));
        _db.VacationRequests.Add(Request(86, ErickId, D(2026, 12, 2), 1m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(ErickId);
        var allocation = result.Solicitudes.Single(item => item.VacationId == 86).Assignments.Single();

        Assert.Equal("2025-2026", allocation.Period);
        Assert.Equal(1m, allocation.Days);
        Assert.DoesNotContain(result.Bolsas, bag =>
            bag.Period == "2022-2023" && bag.Bag == VacationMovementBag.Legales && bag.Days > 0m);
        Assert.Equal(29m, result.Bolsas.Single(bag =>
            bag.Period == "2025-2026" && bag.Bag == VacationMovementBag.Legales).Days);
    }

    [Fact]
    public async Task Propuesta_FIFO_y_reserva_futura_respetan_periodo_disponible()
    {
        _db.VacationMovements.AddRange(
            Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2025-2026", 30m, D(2026, 11, 30)),
            Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2022-2023", 30m, D(2026, 11, 30)),
            Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2022-2023", -30m, D(2026, 11, 30)));
        _db.VacationRequests.AddRange(
            Request(87, ErickId, D(2026, 11, 20), 1m),
            Request(88, ErickId, D(2026, 12, 17), 1m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var proposal = await CreateProposal().ProposeAsync(ErickId);
        Assert.All(
            proposal.Solicitudes.Where(item => item.VacationId is 87 or 88),
            request => Assert.Equal("2025-2026", Assert.Single(request.Assignments).Period));

        await using var db = new IbrDbContext(_options);
        var reservations = await VacationReservationBuilder.BuildAsync(
            db, [ErickId], D(2026, 11, 23));

        var reservation = Assert.Single(reservations);
        Assert.Equal(88, reservation.VacationId);
        Assert.Equal(VacationMovementBag.Legales, reservation.Bag);
        Assert.Equal("2025-2026", reservation.Period);
        Assert.Equal(1m, reservation.Days);
    }

    [Fact]
    public async Task Propuesta_FIFO_descuenta_goces_asignados_aunque_el_movimiento_no_tenga_bolsa()
    {
        var goce = new VacationMovement
        {
            EmployeeId = ErickId,
            Type = VacationMovementType.Goce,
            Bag = null,
            Period = null,
            Date = D(2026, 11, 30),
            Days = -2m,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = 89,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
        };
        _db.VacationMovements.AddRange(
            goce,
            Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2025-2026", 30m, D(2026, 11, 30)),
            Movement(ErickId, VacationMovementType.Ajuste, VacationMovementBag.Truncas,
                "2026-2027", 10m, D(2026, 11, 30)));
        _db.VacationRequests.AddRange(
            Request(89, ErickId, D(2025, 11, 1), 2m),
            Request(90, ErickId, D(2026, 12, 2), 1m));
        _db.VacationRequests.Local.Single(item => item.VacationId == 89).EstadoMapeo =
            VacationRequestMapeoEstado.Corte;
        await _db.SaveChangesAsync();
        _db.VacationRequestAssignments.AddRange(
            new VacationRequestAssignment
            {
                VacationId = 89, MovementId = goce.Id, Bag = VacationMovementBag.Legales,
                Period = "2025-2026", Days = 0.9167m, CreatedAt = Now.UtcDateTime,
            },
            new VacationRequestAssignment
            {
                VacationId = 89, MovementId = goce.Id, Bag = VacationMovementBag.Legales,
                Period = "2026-2027", Days = 1.0833m, CreatedAt = Now.UtcDateTime,
            });
        await _db.SaveChangesAsync();
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = ErickId,
            Type = VacationMovementType.Goce,
            Date = D(2026, 12, 1),
            Days = 0.5m,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = 89,
            State = VacationMovementState.Vigente,
            ReversalOfMovementId = goce.Id,
            CreatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(ErickId);
        var allocation = result.Solicitudes.Single(item => item.VacationId == 90).Assignments.Single();

        Assert.Equal("2025-2026", allocation.Period);
        Assert.Equal(28.5833m, result.Bolsas.Single(bag =>
            bag.Period == "2025-2026" && bag.Bag == VacationMovementBag.Legales).Days);
        Assert.Equal(8.9167m, result.Bolsas.Single(bag =>
            bag.Period == "2026-2027" && bag.Bag == VacationMovementBag.Truncas).Days);
    }

    [Fact]
    public async Task Propuesta_FIFO_no_toma_saldo_de_otro_vinculo_y_sigue_fifo_entre_periodos_del_vinculo()
    {
        var employee = await _db.Employees.SingleAsync(row => row.EmployeeId == ErickId);
        employee.HireDate = D(2024, 1, 1);
        _db.EmployeePeriods.Add(new EmployeePeriod
        {
            EmployeeId = ErickId,
            PreviousHireDate = D(2020, 1, 1),
            TerminationDate = D(2023, 12, 31),
            VinculoLaboralId = $"BUK:{ErickId}:2020-01-01",
        });
        var priorLinkAccrual = Movement(ErickId, VacationMovementType.Devengo,
            VacationMovementBag.Legales, "2023-2024", 30m, D(2026, 12, 1));
        priorLinkAccrual.VinculoLaboralId = $"BUK:{ErickId}:2020-01-01";
        var currentLinkAccrual = Movement(ErickId, VacationMovementType.Devengo,
            VacationMovementBag.Legales, "2026-2027", 2m, D(2026, 12, 1));
        currentLinkAccrual.VinculoLaboralId = $"BUK:{ErickId}:2024-01-01";
        _db.VacationMovements.AddRange(priorLinkAccrual, currentLinkAccrual);
        _db.VacationRequests.Add(Request(91, ErickId, D(2026, 12, 2), 3m, D(2026, 12, 4)));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await CreateProposal().ProposeAsync(ErickId);
        Assert.True(result.Solicitudes.Any(item => item.VacationId == 91),
            string.Join(" | ", result.Casos.Select(item => item.Detail)));
        var request = Assert.Single(result.Solicitudes, item => item.VacationId == 91);

        Assert.Equal(VacationProposalStatus.Revision, request.Status);
        var allocation = Assert.Single(request.Assignments);
        Assert.Equal("2026-2027", allocation.Period);
        Assert.Equal(2m, allocation.Days);
        Assert.Contains(result.Bolsas, bag => bag.Period == "2023-2024"
            && bag.VinculoLaboralId == $"BUK:{ErickId}:2020-01-01" && bag.Days == 30m);
    }

    private sealed class CountingCommandInterceptor : DbCommandInterceptor
    {
        private readonly List<string> _commands = [];
        private readonly System.Collections.Concurrent.ConcurrentDictionary<DbCommand, long> _started = new();
        private long _sqlTicks;

        public double SqlMilliseconds => TimeSpan.FromTicks(Interlocked.Read(ref _sqlTicks)).TotalMilliseconds;

        public void Reset()
        {
            lock (_commands)
            {
                _commands.Clear();
                _started.Clear();
                Interlocked.Exchange(ref _sqlTicks, 0);
            }
        }

        public int CountReviewScopeQueries()
        {
            lock (_commands)
            {
                return _commands.Count(text =>
                    text.Contains("\"EstadoRevision\" =", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("[EstadoRevision] =", StringComparison.OrdinalIgnoreCase));
            }
        }

        public int CountCommands()
        {
            lock (_commands) return _commands.Count;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
        {
            Complete(command);
            return base.ReaderExecuted(command, eventData, result);
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            Complete(command);
            return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }

        private void Record(DbCommand command)
        {
            lock (_commands)
            {
                _commands.Add(command.CommandText);
            }
            _started[command] = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        private void Complete(DbCommand command)
        {
            if (_started.TryRemove(command, out var started))
                Interlocked.Add(ref _sqlTicks, TimeSpan.FromSeconds(
                    (double)(System.Diagnostics.Stopwatch.GetTimestamp() - started) / System.Diagnostics.Stopwatch.Frequency).Ticks);
        }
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
        VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
        EarningPeriodId = period,
        Date = date,
        Days = days,
        State = VacationMovementState.Vigente,
        CreatedAt = Now.UtcDateTime,
    };

    private static DateOnly D(int year, int month, int day) => new(year, month, day);
}
