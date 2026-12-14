using Ibr.Application.Mail;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Communication;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Ibr.Web.Components.Portals.ControlVacaciones;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

/// <summary>
/// Flujos de comunicación y conciliación: protección de fechas originales, asociación exacta,
/// envío idempotente y evidencia de las decisiones.
/// </summary>
public sealed class PlanificacionCommunicationTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 15, 0, 0, TimeSpan.Zero);
    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private RecordingMailService _mail = null!;
    private PlanificacionEnvioService _envio = null!;
    private VacationConciliationService _conciliacion = null!;
    private VacationTeamService _team = null!;
    private VacationFractionationService _fractionation = null!;
    private VacationFractionationAttributionService _attributionService = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        _connection.CreateFunction("getutcdate", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(_options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true });
        _db.Employees.AddRange(
            new Employee
            {
                EmployeeId = 1,
                CompanyId = 2,
                FullName = "Jefa Directa",
                Email = "jefa@ibr.com.pe",
                Status = "activo",
                HireDate = new DateOnly(2018, 1, 1)
            },
            new Employee
            {
                EmployeeId = 10,
                CompanyId = 2,
                FullName = "Colaborador Prueba",
                Email = "colaborador@ibr.com.pe",
                Status = "activo",
                BossId = 1,
                HireDate = new DateOnly(2020, 1, 1)
            });
        _db.AppUsers.Add(new AppUser
        {
            UserId = 10,
            EmployeeId = 10,
            EmailCorporativo = "colaborador@ibr.com.pe",
            IsActive = true,
            AuthenticationSource = AppUserAuthentication.EntraId
        });
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2026-2027",
            PeriodStartDate = new DateOnly(2026, 8, 1),
            PeriodEndDate = new DateOnly(2027, 7, 31),
            MaxUseDate = new DateOnly(2028, 7, 31),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            PendingBalance = 30m,
            VinculoLaboralId = "BUK:10:2020-01-01",
            EarningPeriodId = "2026-2027",
            CalculatedAt = Now.UtcDateTime,
        });
        _db.IntegrationConnections.Add(new IntegrationConnection
        {
            ConnectionId = 1,
            ConnectionName = "Buk",
            Provider = IntegrationProvider.Buk,
            BaseUrl = "https://buk.test",
            SecretKey = "Integrations:Buk:Token",
            CreatedAt = Now.UtcDateTime
        });
        _db.IntegrationEndpoints.Add(new IntegrationEndpoint
        {
            EndpointId = 1,
            ConnectionId = 1,
            Code = "vacations",
            Path = "/vacations",
            CronExpression = "0 3,12,17 * * *",
            TimeZoneId = "America/Lima",
            IsEnabled = true,
            CreatedAt = Now.UtcDateTime
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var clock = new FixedClock(Now);
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var factory = new TestFactory(_options);
        var writeGuard = new AllowAllWriteGuard();
        var policyService = new VacationFractionationPolicyService(factory, writeGuard, clock);
        var attributionReader = new VacationFractionationAttributionReader(factory);
        _fractionation = new VacationFractionationService(factory, clock, null, policyService, attributionReader);
        _attributionService = new VacationFractionationAttributionService(factory, writeGuard, clock, _fractionation);
        _team = new VacationTeamService(
            factory,
            new FakeSettings(),
            new FakeAdminService(),
            clock,
            new MemoryCache(new MemoryCacheOptions()),
            scopeFactory,
            NullLogger<VacationTeamService>.Instance,
            fractionationService: _fractionation,
            attributionService: _attributionService);
        _mail = new RecordingMailService();
        _envio = new PlanificacionEnvioService(
            new TestFactory(_options),
            _team,
            null,
            _mail,
            clock,
            Options.Create(new PlanificacionEnvioOptions
            {
                DominiosAutorizados = ["ibr.com.pe"],
                MaxCC = 10
            }),
            contentRootPath: null);
        _conciliacion = new VacationConciliationService(new TestFactory(_options), _team, null, clock);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Coincidencia_exacta_persiste_SolicitudId_sin_cambiar_fechas()
    {
        var plan = await AddPlan(10, D(12, 1), D(12, 5));
        await AddRequest(5001, 10, D(12, 1), D(12, 5), "submitted");

        var page = await _conciliacion.GetAsync(1, 10, false);

        _db.ChangeTracker.Clear();
        var stored = await _db.VacationPlans.SingleAsync(row => row.Id == plan);
        Assert.Equal(5001, stored.SolicitudId);
        Assert.Equal(VacationPlanStatus.Confirmado, stored.Estado);
        Assert.Equal(D(12, 1), stored.FechaInicioPropuesta);
        Assert.Equal(D(12, 5), stored.FechaFinPropuesta);
        var item = Assert.Single(page!.Items);
        Assert.Equal(PlanificacionConciliacionClasificacion.Coincide, item.Clasificacion);
    }

    [Fact]
    public async Task Conciliacion_transfiere_evidencia_a_solicitud_sin_doble_consumo()
    {
        var start = D(12, 1);
        var end = D(12, 5);
        var planId = await AddPlan(10, start, end);
        await AddRequest(5011, 10, start, end, "approved");
        var ledger = await _db.LedgerFinales.SingleAsync(row => row.EmployeeId == 10);
        ledger.VinculoLaboralId = "BUK:10:2020-01-01";
        ledger.EarningPeriodId = "2026-2027";
        _db.VacationFractionationPolicies.Add(new VacationFractionationPolicyRecord
        {
            EmployeeId = 10,
            VinculoLaboralId = "BUK:10:2020-01-01",
            EarningPeriodId = "2026-2027",
            Policy = nameof(VacationFractionationPolicy.FixedFlexible7815),
            PolicyVersion = "test-v1",
            AdoptedAt = Now.UtcDateTime,
            Reason = "Política de prueba",
            Origin = VacationFractionationPolicyOrigin.Confirmed,
            ResponsibleEmployeeId = 1,
            ResponsibleEmail = "jefa@ibr.com.pe",
            CreatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.VacationFractionationAttributions.Add(new VacationFractionationAttributionRecord
        {
            EmployeeId = 10,
            VinculoLaboralId = "BUK:10:2020-01-01",
            EarningPeriodId = "2026-2027",
            OriginType = VacationFractionationOriginType.Plan,
            OriginId = planId,
            Block = "Flexible",
            Days = 5m,
            Attribution = "Confirmada",
            EvidenceJson = $$"""[{"Period":"2026-2027","StartDate":"{{start:yyyy-MM-dd}}","EndDate":"{{end:yyyy-MM-dd}}","Days":5,"Policy":0,"Block":2}]""",
            CreatedAt = Now.UtcDateTime,
            CreatedByEmployeeId = 1,
            CreatedByEmail = "jefa@ibr.com.pe",
        });
        await _db.SaveChangesAsync();

        await VacationPlanReconciler.ReconcileAsync(_db, [10], new FixedClock(Now));
        _db.ChangeTracker.Clear();
        var linkedPlan = await _db.VacationPlans.SingleAsync(row => row.Id == planId);
        Assert.Equal(5011, linkedPlan.SolicitudId);
        Assert.Equal(2, await _db.VacationFractionationAttributions.CountAsync());
        Assert.Contains(await _db.VacationFractionationAttributions.ToListAsync(), row =>
            row.OriginType == VacationFractionationOriginType.Plan && row.OriginId == planId);
        Assert.Contains(await _db.VacationFractionationAttributions.ToListAsync(), row =>
            row.OriginType == VacationFractionationOriginType.Request && row.OriginId == 5011);

        var fractionation = new VacationFractionationService(new TestFactory(_options), new FixedClock(Now));
        var diagnostic = Assert.Single(await fractionation.BuildAsync([10], DateOnly.FromDateTime(Now.DateTime)));
        Assert.Equal(5m, diagnostic.Flexible.Reserved);
    }

    [Fact]
    public async Task Coincidencia_parcial_no_modifica_el_plan_y_se_marca_descuadre()
    {
        var plan = await AddPlan(10, D(12, 1), D(12, 10));
        await AddRequest(5002, 10, D(12, 3), D(12, 7), "submitted");

        var page = await _conciliacion.GetAsync(1, 10, false);

        _db.ChangeTracker.Clear();
        var stored = await _db.VacationPlans.SingleAsync(row => row.Id == plan);
        Assert.Equal(D(12, 1), stored.FechaInicioPropuesta);
        Assert.Equal(D(12, 10), stored.FechaFinPropuesta);
        Assert.Null(stored.SolicitudId);
        Assert.Equal(VacationPlanStatus.Pendiente, stored.Estado);

        var item = Assert.Single(page!.Items);
        Assert.Equal(PlanificacionConciliacionClasificacion.Descuadre, item.Clasificacion);
        Assert.True(item.RequiresReview);
        Assert.True(item.CanAdapt);
    }

    [Fact]
    public async Task Solicitud_sin_planificacion_se_identifica_y_no_se_ofrece_como_plan_local()
    {
        await AddRequest(5003, 10, D(12, 10), D(12, 12), "submitted");

        var conciliacion = await _conciliacion.GetAsync(1, 10, false);
        var envio = await _envio.GetAsync(1, 10, false);

        var item = Assert.Single(conciliacion!.Items);
        Assert.Equal(PlanificacionConciliacionClasificacion.SolicitudSinPlanificacion, item.Clasificacion);
        Assert.True(item.CanIncorporate);
        Assert.Empty(envio!.Planes);
    }

    [Fact]
    public async Task Solicitud_aprobada_sin_plan_queda_para_revision_y_no_se_ofrece_para_incorporacion()
    {
        await AddRequest(5093, 10, D(12, 10), D(12, 12), "approved");

        var page = await _conciliacion.GetAsync(1, 10, false);
        var item = Assert.Single(page!.Items);

        Assert.True(item.RequiresReview);
        Assert.False(item.CanIncorporate);
        Assert.Contains("revisión", item.Detalle, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Solicitud_pendiente_no_se_incorpora_sin_distribucion_validada()
    {
        await AddRequest(5094, 10, D(12, 10), D(12, 19), "submitted");

        var result = await _team.VincularSolicitudAMatrizAsync(1, 5094, unrestricted: false);

        Assert.False(result.Succeeded);
        Assert.Contains("distribución", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await _db.VacationPlans.Where(plan => plan.EmployeeId == 10).ToListAsync());
    }

    [Fact]
    public async Task Solicitud_de_10_dias_con_solo_bloque_8_y_dos_flexibles_permanece_pendiente()
    {
        const int vacationId = 5095;
        await AddRequest(vacationId, 10, D(12, 10), D(12, 19), "submitted");
        await EnsureAvailabilityPolicyAsync();

        var usedDates = new DateOnly(2026, 11, 15);
        var consumedPlan = new VacationPlan
        {
            EmployeeId = 10,
            FechaInicioPropuesta = usedDates,
            FechaFinPropuesta = usedDates.AddDays(19),
            DiasPropuestos = 20,
            Estado = VacationPlanStatus.Pendiente,
            Origen = VacationPlanOrigin.Aprobador,
            CreatedAt = Now.UtcDateTime,
            UpdatedAt = Now.UtcDateTime,
        };
        var consumedAllocation = new[]
        {
            new VacationPlanningAllocationLeg("2026-2027", "BUK:10:2020-01-01", "2026-2027",
                VacationFractionationPolicy.FixedFlexible7815, VacationFractionationBlock.Fixed7, 7, usedDates, usedDates.AddDays(6)),
            new VacationPlanningAllocationLeg("2026-2027", "BUK:10:2020-01-01", "2026-2027",
                VacationFractionationPolicy.FixedFlexible7815, VacationFractionationBlock.Flexible, 13, usedDates.AddDays(7), usedDates.AddDays(19))
        };
        await using (var transaction = await _db.Database.BeginTransactionAsync())
        {
            _db.VacationPlans.Add(consumedPlan);
            await _db.SaveChangesAsync();
            await _attributionService.ReplacePlanDistributionAsync(_db, consumedPlan, consumedAllocation, 1, "jefa@ibr.com.pe");
            await transaction.CommitAsync();
        }

        var simulation = await _team.SimularDisponibilidadAsync(1, 10, D(12, 10), D(12, 19), false,
            excludeVacationId: vacationId);
        Assert.NotNull(simulation);
        var proposal = Assert.Single(simulation!.Alternatives);
        Assert.Equal(new[] { VacationFractionationBlock.Fixed8, VacationFractionationBlock.Flexible },
            proposal.Legs.OrderBy(leg => leg.StartDate).Select(leg => leg.Block).ToArray());
        Assert.Equal(new[] { 8, 2 }, proposal.Legs.OrderBy(leg => leg.StartDate).Select(leg => leg.Days).ToArray());

        var result = await _team.VincularSolicitudAMatrizAsync(
            1, vacationId, unrestricted: false, allocation: proposal.Legs);

        Assert.False(result.Succeeded);
        Assert.Contains("regularización", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("submitted", (await _db.VacationRequests.SingleAsync(row => row.VacationId == vacationId)).Status);
        Assert.Empty(await _db.VacationPlans.Where(plan => plan.SolicitudId == vacationId).ToListAsync());
    }

    [Fact]
    public async Task Plan_sin_solicitud_sigue_disponible_para_enviar()
    {
        await AddPlan(10, D(12, 15), D(12, 18));

        var conciliacion = await _conciliacion.GetAsync(1, 10, false);
        var envio = await _envio.GetAsync(1, 10, false);

        Assert.Equal(PlanificacionConciliacionClasificacion.PorSolicitar, Assert.Single(conciliacion!.Items).Clasificacion);
        var item = Assert.Single(envio!.Planes);
        Assert.True(item.CanSelect);
        Assert.Equal(PlanificacionEnvioEstado.SinComunicar, item.EstadoComunicacion);
    }

    [Fact]
    public async Task Plan_dividido_con_un_tramo_conciliado_solo_expone_el_tramo_pendiente()
    {
        await AddPlan(10, D(12, 1), D(12, 5), connectId: "GRP-1");
        await AddPlan(10, D(12, 10), D(12, 12), connectId: "GRP-1");
        await AddRequest(5004, 10, D(12, 1), D(12, 5), "submitted");

        var envio = await _envio.GetAsync(1, 10, false);

        var item = Assert.Single(envio!.Planes);
        Assert.Equal(D(12, 10), item.StartDate);
        Assert.True(item.IsSplitPart);
    }

    [Fact]
    public async Task Dos_planes_candidatos_para_una_solicitud_quedan_ambiguos()
    {
        await AddPlan(10, D(12, 1), D(12, 5));
        await AddPlan(10, D(12, 1), D(12, 5));
        await AddRequest(5005, 10, D(12, 1), D(12, 5), "submitted");

        var page = await _conciliacion.GetAsync(1, 10, false);

        Assert.Equal(2, page!.Items.Count);
        Assert.All(page.Items, item =>
        {
            Assert.Equal(PlanificacionConciliacionClasificacion.AsociacionAmbigua, item.Clasificacion);
            Assert.True(item.CanMatch);
        });
        var envio = await _envio.GetAsync(1, 10, false);
        Assert.Equal(2, envio!.Planes.Count);
        Assert.All(envio.Planes, item =>
        {
            Assert.False(item.CanSelect);
            Assert.True(item.RequiresConciliation);
        });
    }

    [Fact]
    public async Task Solicitud_rechazada_limpia_el_vinculo_y_reabre_el_plan_local()
    {
        await AddRequest(5006, 10, D(12, 1), D(12, 5), "rejected");
        var plan = await AddPlan(10, D(12, 1), D(12, 5), estado: VacationPlanStatus.Confirmado, solicitudId: 5006);

        await _conciliacion.GetAsync(1, 10, false);

        _db.ChangeTracker.Clear();
        var stored = await _db.VacationPlans.SingleAsync(row => row.Id == plan);
        Assert.Null(stored.SolicitudId);
        Assert.Equal(VacationPlanStatus.Pendiente, stored.Estado);
    }

    [Fact]
    public async Task Solicitud_aprobada_con_descuadre_conserva_su_estado_oficial()
    {
        await AddPlan(10, D(12, 1), D(12, 8));
        await AddRequest(5007, 10, D(12, 3), D(12, 7), "approved");

        var page = await _conciliacion.GetAsync(1, 10, false);

        Assert.Equal(PlanificacionConciliacionClasificacion.Descuadre, Assert.Single(page!.Items).Clasificacion);
        _db.ChangeTracker.Clear();
        Assert.Equal("approved", (await _db.VacationRequests.SingleAsync(request => request.VacationId == 5007)).Status);
    }

    [Fact]
    public async Task Ajuste_manual_conserva_evidencia_antes_y_despues()
    {
        var plan = await AddPlan(10, D(12, 1), D(12, 8));
        await AddRequest(5008, 10, D(12, 3), D(12, 7), "submitted");
        var item = Assert.Single((await _conciliacion.GetAsync(1, 10, false))!.Items);

        var result = await _conciliacion.ResolveAsync(new PlanificacionConciliacionResolveRequest(
            1, 10, false, PlanificacionConciliacionDecision.Adaptar, item.PlanId, item.VacationId,
            "Se adapta a la solicitud oficial.",
            await AllocationFor(item.PlanId, item.VacationId, D(12, 3), D(12, 7))));

        Assert.True(result.Succeeded, result.Error);
        _db.ChangeTracker.Clear();
        var stored = await _db.VacationPlans.SingleAsync(row => row.Id == plan);
        Assert.Equal(D(12, 3), stored.FechaInicioPropuesta);
        Assert.Equal(D(12, 7), stored.FechaFinPropuesta);
        Assert.Equal(5008, stored.SolicitudId);
        var log = await _db.PlanificacionConciliacionLogs.SingleAsync();
        Assert.Equal(PlanificacionConciliacionDecision.Adaptar, log.Accion);
        Assert.False(string.IsNullOrWhiteSpace(log.AntesJson));
        Assert.False(string.IsNullOrWhiteSpace(log.DespuesJson));
        Assert.Contains("2026-12-01", log.AntesJson);
    }

    [Fact]
    public async Task Mantener_planificacion_registra_decision_sin_tocar_fechas_ni_BUK()
    {
        var plan = await AddPlan(10, D(12, 1), D(12, 8));
        await AddRequest(5009, 10, D(12, 3), D(12, 7), "submitted");
        var item = Assert.Single((await _conciliacion.GetAsync(1, 10, false))!.Items);

        var result = await _conciliacion.ResolveAsync(new PlanificacionConciliacionResolveRequest(
            1, 10, false, PlanificacionConciliacionDecision.Mantener, item.PlanId, item.VacationId,
            "Se pedirá corregir en BUK."));

        Assert.True(result.Succeeded, result.Error);
        _db.ChangeTracker.Clear();
        var stored = await _db.VacationPlans.SingleAsync(row => row.Id == plan);
        Assert.Equal(D(12, 1), stored.FechaInicioPropuesta);
        Assert.Null(stored.SolicitudId);
        Assert.Equal("submitted", (await _db.VacationRequests.SingleAsync(request => request.VacationId == 5009)).Status);
        Assert.Equal(PlanificacionConciliacionDecision.Mantener, (await _db.PlanificacionConciliacionLogs.SingleAsync()).Accion);
    }

    [Fact]
    public async Task Plan_conciliado_desaparece_de_enviables()
    {
        await AddPlan(10, D(12, 1), D(12, 5));
        await AddRequest(5010, 10, D(12, 1), D(12, 5), "submitted");

        var page = await _envio.GetAsync(1, 10, false);

        Assert.Empty(page!.Planes);
        Assert.Equal(0, page.Resumen.PlanesPendientes);
    }

    [Fact]
    public async Task Vista_previa_genera_html_y_excel_con_las_mismas_fechas()
    {
        var plan = await AddPlan(10, D(12, 15), D(12, 18));

        var preview = await _envio.PrepareAsync(1, 10, false, [plan]);

        Assert.Contains("15/12/2026", preview.CuerpoHtml);
        Assert.Contains("18/12/2026", preview.CuerpoHtml);
        Assert.Contains("Planificacion_Vacaciones_", preview.NombreAdjunto);
        Assert.True(preview.AdjuntoExcel.Length > 1000);
        Assert.Equal(preview.TotalDias, preview.Planes.Sum(row => row.Days));
    }

    [Fact]
    public async Task Vista_previa_y_envio_conservan_las_atribuciones_de_fraccionamiento()
    {
        var start = D(12, 15);
        var end = D(12, 18);
        var planId = await AddPlan(10, start, end);
        _db.VacationFractionationPolicies.Add(new VacationFractionationPolicyRecord
        {
            EmployeeId = 10,
            VinculoLaboralId = "BUK:10:2020-01-01",
            EarningPeriodId = "2026-2027",
            Policy = nameof(VacationFractionationPolicy.FixedFlexible7815),
            PolicyVersion = "test-v1",
            AdoptedAt = Now.UtcDateTime,
            Reason = "Política de prueba",
            Origin = VacationFractionationPolicyOrigin.Confirmed,
            ResponsibleEmployeeId = 1,
            ResponsibleEmail = "jefa@ibr.com.pe",
            CreatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.VacationFractionationAttributions.Add(new VacationFractionationAttributionRecord
        {
            EmployeeId = 10,
            VinculoLaboralId = "BUK:10:2020-01-01",
            EarningPeriodId = "2026-2027",
            OriginType = VacationFractionationOriginType.Plan,
            OriginId = planId,
            Block = "Flexible",
            Days = 4m,
            Attribution = "Confirmada",
            EvidenceJson = $$"""[{"Period":"2026-2027","StartDate":"{{start:yyyy-MM-dd}}","EndDate":"{{end:yyyy-MM-dd}}","Days":4,"Policy":0,"Block":2}]""",
            CreatedAt = Now.UtcDateTime,
            CreatedByEmployeeId = 1,
            CreatedByEmail = "jefa@ibr.com.pe",
        });
        await _db.SaveChangesAsync();

        var preview = await _envio.PrepareAsync(1, 10, false, [planId]);
        var snapshot = Assert.Single(preview.Planes);
        var attribution = Assert.Single(snapshot.AtribucionesFraccionamiento!);
        Assert.Equal("Flexible", attribution.Bloque);
        Assert.Equal(4m, attribution.Dias);

        var result = await _envio.SendAsync(new PlanificacionEnvioSendRequest(
            1, 10, false, [planId], preview.ClaveIdempotencia, preview.HuellaPlanes,
            "colaborador@ibr.com.pe"));
        Assert.True(result.Succeeded, result.Error);
        _db.ChangeTracker.Clear();
        var persistedSnapshot = await _db.PlanificacionEnvioDetalles
            .Select(detail => detail.SnapshotJson).SingleAsync();
        Assert.Contains("atribucionesFraccionamiento", persistedSnapshot);
        Assert.Contains("Flexible", persistedSnapshot);
    }

    [Fact]
    public async Task Correo_corporativo_del_usuario_es_el_destinatario_sugerido()
    {
        var employee = await _db.Employees.SingleAsync(row => row.EmployeeId == 10);
        employee.Email = "correo.buk@gmail.com";
        await _db.SaveChangesAsync();
        var plan = await AddPlan(10, D(12, 15), D(12, 18));

        var page = await _envio.GetAsync(1, 10, false);
        var preview = await _envio.PrepareAsync(1, 10, false, [plan]);

        Assert.Equal("colaborador@ibr.com.pe", page!.EmployeeEmail);
        Assert.True(page.EmailAutorizado);
        Assert.Equal("colaborador@ibr.com.pe", preview.DestinatarioSugerido);
        Assert.True(preview.EmailAutorizado);
    }

    [Fact]
    public async Task Correo_corporativo_no_autorizado_bloquea_el_envio()
    {
        var user = await _db.AppUsers.SingleAsync(row => row.UserId == 10);
        user.EmailCorporativo = "colaborador@gmail.com";
        await _db.SaveChangesAsync();
        var plan = await AddPlan(10, D(12, 15), D(12, 18));
        var preview = await _envio.PrepareAsync(1, 10, false, [plan]);

        var result = await _envio.SendAsync(new PlanificacionEnvioSendRequest(
            1, 10, false, [plan], preview.ClaveIdempotencia, preview.HuellaPlanes,
            "colaborador@gmail.com"));

        Assert.False(result.Succeeded);
        Assert.False(preview.EmailAutorizado);
        Assert.Empty(_mail.Sent);
    }

    [Fact]
    public async Task Envio_con_CC_es_idempotente_y_conserva_snapshot()
    {
        var plan = await AddPlan(10, D(12, 15), D(12, 18));
        var preview = await _envio.PrepareAsync(1, 10, false, [plan]);
        var request = new PlanificacionEnvioSendRequest(
            1, 10, false, [plan], preview.ClaveIdempotencia, preview.HuellaPlanes,
            "colaborador@ibr.com.pe", ["jefa@ibr.com.pe"]);

        var first = await _envio.SendAsync(request);
        var second = await _envio.SendAsync(request);

        Assert.True(first.Succeeded, first.Error);
        Assert.True(second.Succeeded, second.Error);
        Assert.Single(_mail.Sent);
        Assert.Equal(["jefa@ibr.com.pe"], _mail.Sent[0].Cc);
        _db.ChangeTracker.Clear();
        Assert.Equal(PlanificacionEnvioResultado.Aceptado, (await _db.PlanificacionEnvios.SingleAsync()).Resultado);
        Assert.Single(await _db.PlanificacionEnvioDetalles.ToListAsync());
    }

    [Fact]
    public async Task Reenvio_voluntario_usa_nueva_vista_y_se_distingue_del_duplicado()
    {
        var plan = await AddPlan(10, D(12, 15), D(12, 18));
        var firstPreview = await _envio.PrepareAsync(1, 10, false, [plan]);
        var first = await _envio.SendAsync(new PlanificacionEnvioSendRequest(
            1, 10, false, [plan], firstPreview.ClaveIdempotencia, firstPreview.HuellaPlanes,
            "colaborador@ibr.com.pe"));
        Assert.True(first.Succeeded, first.Error);

        var secondPreview = await _envio.PrepareAsync(1, 10, false, [plan]);
        Assert.Equal(PlanificacionEnvioTipo.Reenvio, secondPreview.TipoEnvio);
        Assert.NotEqual(firstPreview.ClaveIdempotencia, secondPreview.ClaveIdempotencia);

        var second = await _envio.SendAsync(new PlanificacionEnvioSendRequest(
            1, 10, false, [plan], secondPreview.ClaveIdempotencia, secondPreview.HuellaPlanes,
            "colaborador@ibr.com.pe"));
        Assert.True(second.Succeeded, second.Error);
        Assert.Equal(2, _mail.Sent.Count);
    }

    [Fact]
    public async Task Plan_modificado_despues_del_envio_se_marca_en_la_bandeja()
    {
        var plan = await AddPlan(10, D(12, 15), D(12, 18));
        var preview = await _envio.PrepareAsync(1, 10, false, [plan]);
        Assert.True((await _envio.SendAsync(new PlanificacionEnvioSendRequest(
            1, 10, false, [plan], preview.ClaveIdempotencia, preview.HuellaPlanes,
            "colaborador@ibr.com.pe"))).Succeeded);

        await using (var db = new IbrDbContext(_options))
        {
            var stored = await db.VacationPlans.SingleAsync(row => row.Id == plan);
            stored.UpdatedAt = Now.UtcDateTime.AddMinutes(5);
            stored.FechaFinPropuesta = D(12, 19);
            stored.DiasPropuestos = 5m;
            await db.SaveChangesAsync();
        }

        var page = await _envio.GetAsync(1, 10, false);
        Assert.Equal(PlanificacionEnvioEstado.Modificado, Assert.Single(page!.Planes).EstadoComunicacion);
    }

    [Fact]
    public async Task Plan_cambiado_despues_de_la_vista_previa_exige_confirmacion_nueva()
    {
        var plan = await AddPlan(10, D(12, 15), D(12, 18));
        var preview = await _envio.PrepareAsync(1, 10, false, [plan]);
        await using (var db = new IbrDbContext(_options))
        {
            var stored = await db.VacationPlans.SingleAsync(row => row.Id == plan);
            stored.FechaFinPropuesta = D(12, 20);
            stored.DiasPropuestos = 6m;
            stored.UpdatedAt = Now.UtcDateTime.AddMinutes(2);
            await db.SaveChangesAsync();
        }

        var result = await _envio.SendAsync(new PlanificacionEnvioSendRequest(
            1, 10, false, [plan], preview.ClaveIdempotencia, preview.HuellaPlanes,
            "colaborador@ibr.com.pe"));

        Assert.False(result.Succeeded);
        Assert.True(result.RequiereNuevaVistaPrevia);
        Assert.Empty(_mail.Sent);
    }

        [Fact]
    public async Task Plan_dividido_con_ambos_tramos_conciliados_no_se_ofrece_para_envio()
    {
        await AddPlan(10, D(12, 1), D(12, 5), connectId: "GRP-2");
        await AddPlan(10, D(12, 10), D(12, 12), connectId: "GRP-2");
        await AddRequest(5012, 10, D(12, 1), D(12, 5), "submitted");
        await AddRequest(5013, 10, D(12, 10), D(12, 12), "approved");

        var envio = await _envio.GetAsync(1, 10, false);
        var conciliacion = await _conciliacion.GetAsync(1, 10, false);

        Assert.Empty(envio!.Planes);
        Assert.Equal(2, conciliacion!.Items.Count);
        Assert.All(conciliacion.Items, item => Assert.Equal(PlanificacionConciliacionClasificacion.Coincide, item.Clasificacion));
    }

    [Fact]
    public async Task Incorporar_solicitud_sin_planificacion_deja_plan_trazable_y_log()
    {
        await AddRequest(5014, 10, D(12, 10), D(12, 12), "submitted");
        var item = Assert.Single((await _conciliacion.GetAsync(1, 10, false))!.Items);
        var allocation = await AllocationFor(item.PlanId, item.VacationId, D(12, 10), D(12, 12));

        var result = await _conciliacion.ResolveAsync(new PlanificacionConciliacionResolveRequest(
            1, 10, false, PlanificacionConciliacionDecision.Incorporar, item.PlanId, item.VacationId,
            "Solicitud reconocida por el aprobador.", allocation));

        Assert.True(result.Succeeded, result.Error);
        _db.ChangeTracker.Clear();
        var plan = await _db.VacationPlans.SingleAsync(row => row.EmployeeId == 10);
        Assert.Equal(5014, plan.SolicitudId);
        Assert.Equal(VacationPlanOrigin.BukIncorporado, plan.Origen);
        Assert.Contains(VacationPlanOrigin.IncorporadoPrefix, plan.Observaciones);
        var attribution = Assert.Single(await _db.VacationFractionationAttributions
            .Where(row => row.OriginType == VacationFractionationOriginType.Plan && row.OriginId == plan.Id)
            .ToListAsync());
        Assert.Equal("Flexible", attribution.Block);
        Assert.Equal(3m, attribution.Days);
        var diagnostic = Assert.Single(await _fractionation.BuildAsync(
            [10], DateOnly.FromDateTime(Now.DateTime), includePersistedMetadata: true));
        Assert.Equal(3m, diagnostic.Flexible.Planned);
        Assert.Equal(PlanificacionConciliacionDecision.Incorporar, (await _db.PlanificacionConciliacionLogs.SingleAsync()).Accion);

        var duplicate = await _team.VincularSolicitudAMatrizAsync(
            1, 5014, unrestricted: false, allocation: await AllocationFor(plan.Id, 5014, D(12, 10), D(12, 12)));
        Assert.False(duplicate.Succeeded);
        Assert.Single(await _db.VacationPlans.Where(row => row.SolicitudId == 5014).ToListAsync());
    }

    [Fact]
    public async Task Regularizacion_historica_incorpora_espejo_audita_y_es_idempotente()
    {
        await AddRequest(6100, 10, D(11, 4), D(11, 10), "approved");
        var plan = new VacationPlan
        {
            EmployeeId = 10,
            FechaInicioPropuesta = D(11, 4),
            FechaFinPropuesta = D(11, 10),
            DiasPropuestos = 7m,
            Estado = VacationPlanStatus.Confirmado,
            Origen = VacationPlanOrigin.BukEspejo,
            SolicitudId = 6100,
            DesgloseBolsas = "[{\"Tipo\":\"Disponible\",\"Dias\":7}]",
            CreatedAt = Now.UtcDateTime,
            UpdatedAt = Now.UtcDateTime
        };
        _db.VacationPlans.Add(plan);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var first = await _conciliacion.RegularizarHistoricosAsync(new(
            [plan.Id], D(11, 1), D(11, 30), "Regularización de prueba.", ActorEmployeeId: 1));

        Assert.True(first.Succeeded, first.Error);
        Assert.Equal(1, first.Regularizados);
        Assert.Equal([10], first.EmpleadosAfectados);
        _db.ChangeTracker.Clear();
        var stored = await _db.VacationPlans.SingleAsync(row => row.Id == plan.Id);
        Assert.Equal(VacationPlanOrigin.BukIncorporado, stored.Origen);
        Assert.Equal(6100, stored.SolicitudId);
        Assert.Equal(D(11, 4), stored.FechaInicioPropuesta);
        Assert.Equal(D(11, 10), stored.FechaFinPropuesta);
        Assert.Equal(7m, stored.DiasPropuestos);
        Assert.Equal("[{\"Tipo\":\"Disponible\",\"Dias\":7}]", stored.DesgloseBolsas);
        var log = await _db.PlanificacionConciliacionLogs.SingleAsync();
        Assert.Equal(PlanificacionConciliacionDecision.Incorporar, log.Accion);

        var second = await _conciliacion.RegularizarHistoricosAsync(new(
            [plan.Id], D(11, 1), D(11, 30), "Regularización de prueba.", ActorEmployeeId: 1));

        Assert.True(second.Succeeded, second.Error);
        Assert.Equal(0, second.Regularizados);
        Assert.Equal(1, second.Omitidos);
        Assert.Equal(1, await _db.PlanificacionConciliacionLogs.CountAsync());
    }

    [Fact]
    public async Task Regularizacion_historica_aborta_sin_escribir_si_hay_solapamiento()
    {
        await AddRequest(6101, 10, D(11, 4), D(11, 10), "approved");
        var mirror = new VacationPlan
        {
            EmployeeId = 10,
            FechaInicioPropuesta = D(11, 4),
            FechaFinPropuesta = D(11, 10),
            DiasPropuestos = 7m,
            Estado = VacationPlanStatus.Confirmado,
            Origen = VacationPlanOrigin.BukEspejo,
            SolicitudId = 6101,
            CreatedAt = Now.UtcDateTime,
            UpdatedAt = Now.UtcDateTime
        };
        _db.VacationPlans.Add(mirror);
        _db.VacationPlans.Add(new VacationPlan
        {
            EmployeeId = 10,
            FechaInicioPropuesta = D(11, 5),
            FechaFinPropuesta = D(11, 6),
            DiasPropuestos = 2m,
            Estado = VacationPlanStatus.Pendiente,
            Origen = VacationPlanOrigin.Aprobador,
            CreatedAt = Now.UtcDateTime,
            UpdatedAt = Now.UtcDateTime
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await _conciliacion.RegularizarHistoricosAsync(new(
            [mirror.Id], D(11, 1), D(11, 30), "Regularización de prueba.", ActorEmployeeId: 1));

        Assert.False(result.Succeeded);
        Assert.Contains("superpone", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, result.Regularizados);
        _db.ChangeTracker.Clear();
        Assert.Equal(VacationPlanOrigin.BukEspejo,
            (await _db.VacationPlans.SingleAsync(row => row.Id == mirror.Id)).Origen);
        Assert.Equal(0, await _db.PlanificacionConciliacionLogs.CountAsync());
    }

    [Fact]
    public async Task Emparejar_manual_resuelve_una_asociacion_ambigua_exacta()
    {
        var first = await AddPlan(10, D(12, 1), D(12, 5));
        await AddPlan(10, D(12, 1), D(12, 5));
        await AddRequest(5015, 10, D(12, 1), D(12, 5), "submitted");
        var item = (await _conciliacion.GetAsync(1, 10, false))!.Items.First(row => row.PlanId == first);

        var result = await _conciliacion.ResolveAsync(new PlanificacionConciliacionResolveRequest(
            1, 10, false, PlanificacionConciliacionDecision.Emparejar, item.PlanId, item.VacationId));

        Assert.True(result.Succeeded, result.Error);
        _db.ChangeTracker.Clear();
        Assert.Equal(5015, (await _db.VacationPlans.SingleAsync(row => row.Id == first)).SolicitudId);
    }

    [Fact]
    public async Task Matriz_no_suma_el_plan_local_que_se_cruza_con_una_solicitud()
    {
        await AddPlan(10, D(12, 1), D(12, 10));
        await AddRequest(5016, 10, D(12, 3), D(12, 7), "submitted");
        await using (var db = new IbrDbContext(_options))
        {
            var ledger = await db.LedgerFinales.SingleAsync(row => row.EmployeeId == 10);
            ledger.MaxUseDate = D(12, 31);
            await db.SaveChangesAsync();
        }

        var matriz = await _team.GetMatrizAsync(1, false);
        var row = Assert.Single(matriz.Rows, item => item.EmployeeId == 10);

        // El plan local de 10 días conserva su cobertura; la solicitud parcial no se suma.
        Assert.Equal(10m, row.PlanCoveredDays);
        Assert.Equal(0m, row.BukCoveredDays);
        Assert.Equal(10m, row.PlanningCoveredDays);
        Assert.Equal(20m, row.PendingPlanningDays);
    }

    [Fact]
    public async Task Estado_de_sincronizacion_expone_ultima_corrida_exitosa()
    {
        _db.IntegrationRuns.AddRange(
            new IntegrationRun
            {
                EndpointId = 1,
                TriggerType = IntegrationTrigger.Cron,
                Status = IntegrationRunStatus.Success,
                StartedAt = Now.UtcDateTime.AddHours(-2),
                FinishedAt = Now.UtcDateTime.AddHours(-2).AddMinutes(4)
            },
            new IntegrationRun
            {
                EndpointId = 1,
                TriggerType = IntegrationTrigger.Cron,
                Status = IntegrationRunStatus.Failed,
                StartedAt = Now.UtcDateTime.AddHours(-1),
                FinishedAt = Now.UtcDateTime.AddHours(-1).AddMinutes(1),
                ErrorMessage = "Timeout de prueba"
            });
        await _db.SaveChangesAsync();

        var page = await _envio.GetAsync(1, 10, false);

        Assert.NotNull(page!.Sync.LastSuccessAtUtc);
        Assert.Equal("Timeout de prueba", page.Sync.LastFailure);
        Assert.False(page.Sync.IsRunning);
    }

    [Fact]
    public async Task Escenario_A_plan_local_de_ocho_dias_es_cobertura_y_deja_diecinueve()
    {
        await SetRiskBase27Async();
        await AddPlan(10, D(12, 3), D(12, 10));

        var row = (await _team.GetMatrizAsync(1, false)).Rows.Single(item => item.EmployeeId == 10);

        Assert.Equal(8m, row.LocalUnconciliatedDays);
        Assert.Equal(0m, row.ConciliatedBukDays);
        Assert.Equal(8m, row.PlanningCoveredDays);
        Assert.Equal(19m, row.PendingPlanningDays);
    }

    [Fact]
    public async Task Solicitud_pasada_pendiente_incorporada_cuenta_junto_a_la_futura()
    {
        await SetRiskBase22Async();
        await AddPlan(10, D(11, 10), D(11, 10));
        await AddPlan(10, D(12, 3), D(12, 3));
        await AddRequest(5030, 10, D(11, 10), D(11, 10), "submitted");
        await AddRequest(5031, 10, D(12, 3), D(12, 3), "submitted");

        var row = (await _team.GetMatrizAsync(1, false)).Rows.Single(item => item.EmployeeId == 10);

        Assert.Equal(0m, row.LocalUnconciliatedDays);
        Assert.Equal(2m, row.ConciliatedBukDays);
        Assert.Equal(2m, row.PlanningCoveredDays);
        Assert.Equal(20m, row.PendingPlanningDays);
        Assert.Equal(0, row.PendingConciliations);
    }

    [Fact]
    public async Task Solicitud_pasada_aprobada_no_duplica_la_cobertura_de_la_futura()
    {
        await SetRiskBase22Async();
        await AddPlan(10, D(11, 10), D(11, 10));
        await AddPlan(10, D(12, 3), D(12, 3));
        await AddRequest(5032, 10, D(11, 10), D(11, 10), "approved");
        await AddRequest(5033, 10, D(12, 3), D(12, 3), "submitted");

        var row = (await _team.GetMatrizAsync(1, false)).Rows.Single(item => item.EmployeeId == 10);

        Assert.Equal(1m, row.ConciliatedBukDays);
        Assert.Equal(1m, row.PlanningCoveredDays);
        Assert.Equal(21m, row.PendingPlanningDays);
    }

    [Fact]
    public async Task Escenario_B_solicitud_parcial_no_cambia_la_cobertura_original()
    {
        await SetRiskBase27Async();
        await AddPlan(10, D(12, 3), D(12, 10));
        await AddRequest(5020, 10, D(12, 4), D(12, 7), "submitted");

        var row = (await _team.GetMatrizAsync(1, false)).Rows.Single(item => item.EmployeeId == 10);

        Assert.Equal(8m, row.LocalUnconciliatedDays);
        Assert.Equal(0m, row.ConciliatedBukDays);
        Assert.Equal(8m, row.PlanningCoveredDays);
        Assert.Equal(19m, row.PendingPlanningDays);
        Assert.Equal(1, row.PendingConciliations);
    }

    [Fact]
    public async Task Escenario_C_coincidencia_exacta_mueve_la_fuente_sin_cambiar_la_cobertura()
    {
        await SetRiskBase27Async();
        await AddPlan(10, D(12, 3), D(12, 10));
        await AddRequest(5021, 10, D(12, 3), D(12, 10), "submitted");

        var row = (await _team.GetMatrizAsync(1, false)).Rows.Single(item => item.EmployeeId == 10);

        Assert.Equal(0m, row.LocalUnconciliatedDays);
        Assert.Equal(8m, row.ConciliatedBukDays);
        Assert.Equal(8m, row.PlanningCoveredDays);
        Assert.Equal(19m, row.PendingPlanningDays);
    }

    [Fact]
    public async Task Escenario_C_aprobacion_exacta_no_elimina_ni_duplica_la_cobertura()
    {
        await SetRiskBase27Async();
        await AddPlan(10, D(12, 3), D(12, 10));
        await AddRequest(5022, 10, D(12, 3), D(12, 10), "approved");

        var row = (await _team.GetMatrizAsync(1, false)).Rows.Single(item => item.EmployeeId == 10);

        Assert.Equal(0m, row.LocalUnconciliatedDays);
        Assert.Equal(8m, row.ConciliatedBukDays);
        Assert.Equal(8m, row.PlanningCoveredDays);
        Assert.Equal(19m, row.PendingPlanningDays);
        Assert.Equal("approved", (await _db.VacationRequests.SingleAsync(request => request.VacationId == 5022)).Status);
    }

    [Fact]
    public async Task Escenario_D_adaptacion_manual_reduce_la_cobertura_a_cuatro()
    {
        await SetRiskBase27Async();
        var planId = await AddPlan(10, D(12, 3), D(12, 10));
        await AddRequest(5023, 10, D(12, 4), D(12, 7), "submitted");
        var item = Assert.Single((await _conciliacion.GetAsync(1, 10, false))!.Items);

        var result = await _conciliacion.ResolveAsync(new PlanificacionConciliacionResolveRequest(
            1, 10, false, PlanificacionConciliacionDecision.Adaptar, planId, 5023, "Adaptación aprobada.",
            await AllocationFor(planId, 5023, D(12, 4), D(12, 7))));

        Assert.True(result.Succeeded, result.Error);
        var row = (await _team.GetMatrizAsync(1, false)).Rows.Single(item => item.EmployeeId == 10);
        Assert.Equal(0m, row.LocalUnconciliatedDays);
        Assert.Equal(4m, row.ConciliatedBukDays);
        Assert.Equal(4m, row.PlanningCoveredDays);
        Assert.Equal(23m, row.PendingPlanningDays);
        Assert.Equal(0, row.PendingConciliations);
    }

    [Fact]
    public async Task Solicitud_huerfana_no_entra_al_motor_ni_a_la_cobertura()
    {
        await SetRiskBase27Async();
        await AddRequest(5024, 10, D(12, 4), D(12, 7), "submitted");

        var row = (await _team.GetMatrizAsync(1, false)).Rows.Single(item => item.EmployeeId == 10);

        Assert.Equal(0m, row.LocalUnconciliatedDays);
        Assert.Equal(0m, row.ConciliatedBukDays);
        Assert.Equal(0m, row.PlanningCoveredDays);
        Assert.Equal(27m, row.PendingPlanningDays);
        Assert.Equal(1, row.PendingConciliations);
        var mirror = await _db.VacationPlans.SingleAsync(plan => plan.EmployeeId == 10);
        Assert.Equal(VacationPlanOrigin.BukEspejo, mirror.Origen);
        Assert.Equal(1, await _db.VacationPlans.CountAsync(plan => plan.EmployeeId == 10));
    }

    [Fact]
    public async Task Plan_dividido_conserva_solo_el_tramo_pendiente_y_no_duplica()
    {
        await SetRiskBase27Async();
        await AddPlan(10, D(12, 1), D(12, 5), connectId: "GRP-9");
        await AddPlan(10, D(12, 10), D(12, 12), connectId: "GRP-9");
        await AddRequest(5025, 10, D(12, 1), D(12, 5), "submitted");

        var row = (await _team.GetMatrizAsync(1, false)).Rows.Single(item => item.EmployeeId == 10);

        Assert.Equal(3m, row.LocalUnconciliatedDays);
        Assert.Equal(5m, row.ConciliatedBukDays);
        Assert.Equal(8m, row.PlanningCoveredDays);
        Assert.Equal(19m, row.PendingPlanningDays);
        Assert.Equal(0, row.PendingConciliations);
    }

[Fact]
    public async Task Sincronizacion_repetida_no_duplica_el_espejo_de_buk()
    {
        await AddRequest(5011, 10, D(12, 10), D(12, 12), "submitted");

        await _envio.GetAsync(1, 10, false);
        await _envio.GetAsync(1, 10, false);

        var mirror = await _db.VacationPlans.SingleAsync(plan => plan.EmployeeId == 10);
        Assert.Equal(VacationPlanOrigin.BukEspejo, mirror.Origen);
        Assert.Equal(1, await _db.VacationPlans.CountAsync(plan => plan.EmployeeId == 10));
    }

        [Fact]
    public async Task Sincronizacion_repetida_con_descuadre_conserva_la_cobertura_original()
    {
        await SetRiskBase27Async();
        await AddPlan(10, D(12, 3), D(12, 10));
        await AddRequest(5026, 10, D(12, 4), D(12, 7), "submitted");

        var before = (await _team.GetMatrizAsync(1, false)).Rows.Single(item => item.EmployeeId == 10);
        await _envio.GetAsync(1, 10, false);
        await _envio.GetAsync(1, 10, false);
        var after = (await _team.GetMatrizAsync(1, false)).Rows.Single(item => item.EmployeeId == 10);

        Assert.Equal(8m, before.PlanningCoveredDays);
        Assert.Equal(before.PlanningCoveredDays, after.PlanningCoveredDays);
        Assert.Equal(0m, after.ConciliatedBukDays);
        Assert.Equal(1, after.PendingConciliations);
        Assert.Equal(1, await _db.VacationRequests.CountAsync(request => request.VacationId == 5026));
    }

[Fact]
    public void Proximo_horario_se_calcula_en_America_Lima()
    {
        var sync = new PlanificacionSyncStatusDto(false, null, null, null, null, "0 3,12,17 * * *", "America/Lima");
        var next = PlanificacionSyncUi.NextRun(sync, new DateTime(2026, 11, 20, 2, 0, 0, DateTimeKind.Utc));
        Assert.Equal("20/11/2026 03:00", next);
    }

            [Fact]
    public async Task Envio_funciona_sin_la_tabla_obsoleta_Vacaciones_Periodos()
    {
        await _db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS Vacaciones_Periodos");
        var planId = await AddPlan(10, D(12, 15), D(12, 18));

        var page = await _envio.GetAsync(1, 10, false);
        var preview = await _envio.PrepareAsync(1, 10, false, [planId]);

        Assert.NotNull(page);
        Assert.Single(page!.Planes);
        Assert.Contains("2026-2027", preview.CuerpoHtml);
        Assert.True(preview.AdjuntoExcel.Length > 1000);
    }

        [Fact]
    public async Task Envio_identifica_planes_adelantados_desde_su_desglose()
    {
        var planId = await AddPlan(10, D(12, 15), D(12, 17));
        var plan = await _db.VacationPlans.SingleAsync(row => row.Id == planId);
        plan.DesgloseBolsas = """[{"Tipo":"Adelantada","Dias":3}]""";
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var preview = await _envio.PrepareAsync(1, 10, false, [planId]);

        Assert.Equal("Adelantadas", Assert.Single(preview.Planes).TipoVacaciones);
    }

[Fact]
    public async Task Envio_distribuye_un_plan_entre_dos_periodos_historicos()
    {
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2027-2028",
            PeriodStartDate = new DateOnly(2027, 8, 1),
            PeriodEndDate = new DateOnly(2028, 7, 31),
            MaxUseDate = new DateOnly(2029, 7, 31),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            PendingBalance = 30m,
            CalculatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var planId = await AddPlan(10, new DateOnly(2027, 7, 25), new DateOnly(2027, 8, 5));

        var preview = await _envio.PrepareAsync(1, 10, false, [planId]);
        var snapshot = Assert.Single(preview.Planes);

        Assert.NotNull(snapshot.Periodos);
        Assert.Equal(2, snapshot.Periodos!.Count);
        Assert.Equal(12m, snapshot.Periodos.Sum(period => period.Dias));
        Assert.Contains(snapshot.Periodos, period => period.Periodo == "2026-2027" && period.Dias == 7m);
        Assert.Contains(snapshot.Periodos, period => period.Periodo == "2027-2028" && period.Dias == 5m);
        Assert.Contains("2026-2027 (7 d)", snapshot.Periodo);
        Assert.Contains("2027-2028 (5 d)", snapshot.Periodo);
    }

[Fact]
    public async Task Colaborador_sin_dias_prioritarios_ni_proximos_carga_la_matriz()
    {
        _db.ChangeTracker.Clear();
        var ledger = await _db.LedgerFinales.SingleAsync(row => row.EmployeeId == 10);
        ledger.PendingBalance = 2.83m;
        ledger.AccumulatedDays = 0m;
        ledger.ExpiredDays = 0m;
        ledger.MaxUseDate = null;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var matriz = await _team.GetMatrizAsync(1, false);
        var row = Assert.Single(matriz.Rows, item => item.EmployeeId == 10);

        Assert.Equal(2.83m, row.DaysPending);
        Assert.Equal(0m, row.DaysVencido);
        Assert.Equal(0m, row.DaysPorVencer);
        Assert.Equal(0m, row.PlanningCoveredDays);
        Assert.Equal(0m, row.PendingPlanningDays);
        Assert.Empty(row.Blocks);
    }

    [Fact]
    public async Task Conciliacion_regulariza_solicitud_aprobada_historica_sin_tocar_ledger()
    {
        await AddRequest(5100, 10, new DateOnly(2025, 5, 1), new DateOnly(2025, 5, 10), "approved");
        var before = await _db.LedgerFinales.AsNoTracking()
            .Select(row => new { row.EmployeeId, row.Period, row.PendingBalance, row.TakenDays })
            .ToListAsync();

        var page = await _conciliacion.GetAsync(1, 10, false);

        var item = Assert.Single(page!.Items);
        Assert.Equal(PlanificacionConciliacionClasificacion.HistoricaRegularizada, item.Clasificacion);
        Assert.False(item.RequiresReview);
        Assert.False(item.CanIncorporate);
        Assert.Equal(0, page.RequiresReviewCount);
        var after = await _db.LedgerFinales.AsNoTracking()
            .Select(row => new { row.EmployeeId, row.Period, row.PendingBalance, row.TakenDays })
            .ToListAsync();
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Conciliacion_no_regulariza_solicitud_historica_submitted_ni_futura()
    {
        await AddRequest(5101, 10, new DateOnly(2025, 5, 1), new DateOnly(2025, 5, 10), "submitted");
        await AddRequest(5102, 10, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5), "approved");

        var page = await _conciliacion.GetAsync(1, 10, false);

        Assert.Equal(2, page!.RequiresReviewCount);
        Assert.DoesNotContain(page.Items, item =>
            item.Clasificacion == PlanificacionConciliacionClasificacion.HistoricaRegularizada);
        Assert.All(page.Items, item => Assert.True(item.RequiresReview));
    }

    private async Task SetRiskBase27Async()
    {
        _db.ChangeTracker.Clear();
        var ledger = await _db.LedgerFinales.SingleAsync(row => row.EmployeeId == 10);
        ledger.PendingBalance = 27m;
        ledger.MaxUseDate = D(12, 31);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private async Task SetRiskBase22Async()
    {
        _db.ChangeTracker.Clear();
        var ledger = await _db.LedgerFinales.SingleAsync(row => row.EmployeeId == 10);
        ledger.PendingBalance = 22m;
        ledger.MaxUseDate = D(12, 31);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private async Task<int> AddPlan(
        int employeeId,
        DateOnly start,
        DateOnly end,
        string estado = VacationPlanStatus.Pendiente,
        int? solicitudId = null,
        string? connectId = null)
    {
        var plan = new VacationPlan
        {
            EmployeeId = employeeId,
            FechaInicioPropuesta = start,
            FechaFinPropuesta = end,
            DiasPropuestos = end.DayNumber - start.DayNumber + 1,
            Estado = estado,
            SolicitudId = solicitudId,
            ConnectId = connectId,
            CreatedAt = Now.UtcDateTime,
            UpdatedAt = Now.UtcDateTime,
        };
        _db.VacationPlans.Add(plan);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return plan.Id;
    }

    private async Task AddRequest(int id, int employeeId, DateOnly start, DateOnly end, string status)
    {
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = id,
            EmployeeId = employeeId,
            StartDate = start,
            EndDate = end,
            CalendarDays = end.DayNumber - start.DayNumber + 1,
            WorkingDays = end.DayNumber - start.DayNumber + 1,
            Status = status,
            RequestedAt = Now.UtcDateTime.AddDays(-1),
            RequiereAuditoria = false
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private async Task<IReadOnlyList<VacationPlanningAllocationLeg>> AllocationFor(
        int? planId, int? vacationId, DateOnly start, DateOnly end)
    {
        await EnsureAvailabilityPolicyAsync();
        var simulation = await _team.SimularDisponibilidadAsync(
            1, 10, start, end, unrestricted: false, excludePlanId: planId,
            excludeVacationId: vacationId);
        Assert.NotNull(simulation);
        Assert.True(simulation!.IsCovered, simulation.RejectionReason + " " + string.Join(" | ", simulation.Periods.Select(period =>
            $"{period.EarningPeriodId}:{period.FunctionalState}/{period.IsAvailableForPlanning}/{period.ExecutableDaysAvailable}/{period.Fixed7.Pending}/{period.Fixed8.Pending}/{period.Flexible.Pending} [{string.Join(',', period.Issues.Select(issue => issue.Detail))}]")));
        var option = Assert.Single(simulation.Alternatives, alternative => alternative.Legs.Count == 1);
        return option.Legs;
    }

    private async Task EnsureAvailabilityPolicyAsync()
    {
        var ledger = await _db.LedgerFinales.SingleAsync(row => row.EmployeeId == 10);
        ledger.PeriodStartDate = new DateOnly(2025, 8, 1);
        ledger.PeriodEndDate = new DateOnly(2026, 7, 31);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        if (!await _db.VacationFractionationPolicies.AnyAsync(policy => policy.EmployeeId == 10
                && policy.VinculoLaboralId == "BUK:10:2020-01-01" && policy.EarningPeriodId == "2026-2027"))
        {
            _db.VacationFractionationPolicies.Add(new VacationFractionationPolicyRecord
            {
                EmployeeId = 10,
                VinculoLaboralId = "BUK:10:2020-01-01",
                EarningPeriodId = "2026-2027",
                Policy = nameof(VacationFractionationPolicy.FixedFlexible7815),
                PolicyVersion = "test-v1",
                AdoptedAt = Now.UtcDateTime,
                Reason = "Política de prueba",
                Origin = VacationFractionationPolicyOrigin.Confirmed,
                ResponsibleEmployeeId = 1,
                ResponsibleEmail = "jefa@ibr.com.pe",
                CreatedAt = Now.UtcDateTime,
            });
            await _db.SaveChangesAsync();
            _db.ChangeTracker.Clear();
        }
    }

    private static DateOnly D(int month, int day) => new(2026, month, day);

    private sealed class RecordingMailService : IMailService
    {
        public List<MailRequest> Sent { get; } = [];

        public Task SendAsync(MailRequest request, CancellationToken cancellationToken = default)
        {
            Sent.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 30);

        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class FakeAdminService : IVacationAdminService
    {
        public Task<VacationKpisDto> GetKpisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new VacationKpisDto(0, 0, 0, 0));

        public Task<IReadOnlyList<VacationRequestDto>> SearchRequestsAsync(VacationRequestFilterDto filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VacationRequestDto>>([]);

        public Task<IReadOnlyList<EmployeeSearchDto>> SearchEmployeesAsync(string term, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<EmployeeSearchDto>>([]);

        public Task<EmployeeVacationDto?> GetEmployeeVacationsAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<EmployeeVacationDto?>(null);

        public Task<IReadOnlyList<VacationAuditDto>> GetAuditoriaAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VacationAuditDto>>([]);
    }

    private sealed class TestFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
