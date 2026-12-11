using Ibr.Application.Auth;
using Ibr.Application.Mail;
using Ibr.Application.Portals;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Alerts;
using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Ibr.Infrastructure.Vacations.Alerts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class VacationAlertGenerationServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Periodo = new(2026, 11, 1);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private TestDbContextFactory _factory = null!;
    private StubLedgerReader _ledger = null!;
    private VacationAlertReportBuilder _builder = null!;
    private VacationAlertGenerationService _service = null!;
    private VacationAlertQueryService _query = null!;
    private VacationAlertSimulationService _simulation = null!;
    private RecordingMailService _mail = null!;
    private VacationAlertsOptions _alertOptions = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Peru", IsActive = true });
        _db.Employees.AddRange(
            Employee(1, "Abraham Gerente", bossId: null),
            Employee(2, "Erick Jefe", bossId: 1),
            Employee(3, "Ana Jefa", bossId: 1),
            Employee(10, "Crítico Uno", bossId: 2),
            Employee(11, "Alto Dos", bossId: 2),
            Employee(12, "Regularización Tres", bossId: 3),
            Employee(13, "Sin Jefe", bossId: null),
            Employee(14, "Bloqueado Cuatro", bossId: 2));

        _db.AppUsers.AddRange(
            new AppUser { UserId = 1, EmployeeId = 1, EmailCorporativo = "abraham@ibr.com.pe", IsActive = true },
            new AppUser { UserId = 2, EmployeeId = 2, EmailCorporativo = "erick@ibr.com.pe", IsActive = true },
            new AppUser { UserId = 3, EmployeeId = 3, EmailCorporativo = "ana@ibr.com.pe", IsActive = true });

        _db.VacationPlans.AddRange(
            Plan(10, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 6)),
            Plan(10, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 14), deleted: true),
            Plan(11, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5)));

        _db.VacationRequests.AddRange(
            Request(100, 10, new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 10), "submitted"),
            Request(101, 11, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 14), "approved"));

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _ledger = new StubLedgerReader(
            [
                Ledger(10, VacationLedgerCategory.Legales, 20m, new DateOnly(2027, 1, 15)),
                Ledger(11, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 4, 15)),
                Ledger(12, VacationLedgerCategory.LegalesVencidas, 7m, null, accumulated: 3m),
                Ledger(13, VacationLedgerCategory.Legales, 4m, new DateOnly(2027, 1, 15))
            ],
            blocked: new HashSet<int> { 14 });

        _factory = new TestDbContextFactory(options);
        _builder = new VacationAlertReportBuilder(
            _factory,
            new FixedClock(Now),
            new AllowAllPortalAccess(),
            _ledger,
            new CarryPolicyService());
        _service = new VacationAlertGenerationService(
            _factory,
            new FixedClock(Now),
            _builder,
            new AllowAllWriteGuard());
        _query = new VacationAlertQueryService(_factory);
        _mail = new RecordingMailService();
        _alertOptions = new VacationAlertsOptions
        {
            EnvioHabilitado = false,
            PermitirEnvioPrueba = true,
            DominiosAutorizados = ["ibr.com.pe"]
        };
        _simulation = new VacationAlertSimulationService(
            _builder,
            _mail,
            Options.Create(_alertOptions),
            new AllowAllWriteGuard(),
            new FixedClock(Now),
            NullLogger<VacationAlertSimulationService>.Instance);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Dry_run_generates_only_risk_alerts_and_reports_blocked_and_unresolved()
    {
        var result = await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: true));

        Assert.True(result.DryRun);
        Assert.Equal(2, result.AlertasCreadas);
        Assert.Equal(3, result.DetallesCreados);
        Assert.Equal(2, result.NotificacionesPendientes);
        Assert.All(result.Alertas, alert => Assert.Equal(VacationAlertType.Riesgo, alert.Tipo));
        Assert.False(result.InformeCompleto);
        Assert.Single(result.Bloqueados);
        Assert.Equal(14, result.Bloqueados[0].EmployeeId);
        Assert.Single(result.SinAprobador);
        Assert.Equal(13, result.SinAprobador[0].EmployeeId);

        var erick = Assert.Single(result.Alertas, alert => alert.AprobadorEmployeeId == 2);
        Assert.Equal(30m, erick.DiasRiesgoTotal);
        Assert.Equal(11m, erick.DiasPlanificados);
        Assert.Equal(8m, erick.DiasRegistrados);
        Assert.Equal(5m, erick.DiasAprobados);
        Assert.Equal(19m, erick.CoberturaRiesgo);
        Assert.Equal(2, erick.Detalles.Count);
        Assert.Contains(erick.Detalles, detail => detail.Clasificacion == VacationAlertRiskClass.Critico);
        Assert.Contains(erick.Detalles, detail => detail.Clasificacion == VacationAlertRiskClass.Alto);
        Assert.Contains("[Vacaciones]", erick.Asunto);
        Assert.Contains("<table", erick.CuerpoHtml);

        var ana = Assert.Single(result.Alertas, alert => alert.AprobadorEmployeeId == 3);
        Assert.Equal(7m, ana.DiasRiesgoTotal);
        Assert.Equal(VacationAlertRiskClass.Regularizacion, Assert.Single(ana.Detalles).Clasificacion);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(0, await db.VacationAlerts.CountAsync());
        Assert.Equal(0, await db.VacationAlertNotifications.CountAsync());
    }

    [Fact]
    public async Task Persisting_is_idempotent_and_freezes_calendar_and_initial_notification()
    {
        var first = await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: false));

        Assert.Equal(2, first.AlertasCreadas);
        Assert.Equal(2, first.NotificacionesPendientes);

        await using (var db = await _factory.CreateDbContextAsync())
        {
            Assert.Equal(2, await db.VacationAlerts.CountAsync());
            Assert.Equal(3, await db.VacationAlertDetails.CountAsync());
            Assert.All(await db.VacationAlerts.ToListAsync(), alert =>
            {
                Assert.Equal(VacationAlertType.Riesgo, alert.Tipo);
                Assert.Equal(new DateOnly(2026, 11, 25), alert.FechaVencePlan);
                Assert.Equal(new DateOnly(2026, 11, 30), alert.FechaVenceEjecucion);
                Assert.Equal(0m, alert.DiasDevengoTotal);
            });

            var notifications = await db.VacationAlertNotifications.ToListAsync();
            Assert.Equal(2, notifications.Count);
            Assert.All(notifications, notification =>
            {
                Assert.Equal(VacationAlertNotificationState.Pendiente, notification.Estado);
                Assert.Equal(VacationAlertNotificationEvent.Inicial, notification.TipoEvento);
                Assert.Contains("[Vacaciones]", notification.Asunto);
                Assert.Contains("<table", notification.CuerpoHtml);
            });
        }

        var second = await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: false));
        Assert.Equal(0, second.AlertasCreadas);
        Assert.Equal(2, second.AlertasExistentes);

        await using (var db = await _factory.CreateDbContextAsync())
        {
            Assert.Equal(2, await db.VacationAlerts.CountAsync());
            Assert.Equal(2, await db.VacationAlertNotifications.CountAsync());
        }
    }

    [Fact]
    public async Task Query_respects_the_approver_scope_and_returns_the_notification_body()
    {
        await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: false));

        var erickPage = await _query.GetPageAsync(new VacationAlertsQuery(Periodo), currentEmployeeId: 2, unrestricted: false);
        var erick = Assert.Single(erickPage.Alertas);
        Assert.Equal(VacationAlertType.Riesgo, erick.Tipo);
        Assert.Equal(2, erick.TotalColaboradores);
        Assert.Equal(1, erick.TotalNotificaciones);

        var detail = await _query.GetDetailAsync(erick.AlertId, currentEmployeeId: 2, unrestricted: false);
        Assert.NotNull(detail);
        Assert.Equal(2, detail!.Colaboradores.Count);
        Assert.Single(detail.Notificaciones);
        Assert.Contains("<table", detail.Notificaciones[0].CuerpoHtml);

        var anaPage = await _query.GetPageAsync(new VacationAlertsQuery(Periodo), currentEmployeeId: 3, unrestricted: false);
        Assert.Single(anaPage.Alertas);

        var other = await _query.GetPageAsync(new VacationAlertsQuery(Periodo), currentEmployeeId: 1, unrestricted: false);
        Assert.Empty(other.Alertas);

        var admin = await _query.GetPageAsync(new VacationAlertsQuery(Periodo), currentEmployeeId: 0, unrestricted: true);
        Assert.Equal(2, admin.Alertas.Count);
    }

    [Fact]
    public async Task Dispatcher_previews_without_sending_and_blocks_when_envio_is_disabled()
    {
        await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: false));
        var dispatcher = Dispatcher();

        var preview = await dispatcher.DispatchAsync(new VacationAlertDispatchRequest(DryRun: true));
        Assert.Equal(2, preview.Eligible);
        Assert.Equal(2, preview.Candidates.Count);
        Assert.Empty(_mail.Sent);

        var blocked = await dispatcher.DispatchAsync(new VacationAlertDispatchRequest(DryRun: false));
        Assert.Equal(0, blocked.Sent);
        Assert.Contains("deshabilitado", blocked.Notes!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_mail.Sent);
    }

    [Fact]
    public async Task Dispatcher_sends_once_when_enabled_and_marks_notification_sent()
    {
        await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: false));
        _alertOptions.EnvioHabilitado = true;
        var dispatcher = Dispatcher();

        var first = await dispatcher.DispatchAsync(new VacationAlertDispatchRequest(DryRun: false));
        Assert.Equal(2, first.Sent);
        Assert.Equal(2, _mail.Sent.Count);

        var second = await dispatcher.DispatchAsync(new VacationAlertDispatchRequest(DryRun: false));
        Assert.Equal(0, second.Eligible);
        Assert.Equal(2, _mail.Sent.Count);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.All(await db.VacationAlertNotifications.ToListAsync(), notification =>
        {
            Assert.Equal(VacationAlertNotificationState.Enviada, notification.Estado);
            Assert.Equal(1, notification.Intentos);
            Assert.NotNull(notification.EnviadaEl);
        });
    }

    [Fact]
    public async Task Simulator_builds_test_email_without_creating_alerts_and_strips_cc()
    {
        var preview = await _simulation.PrepareAsync(2, "qa@ibr.com.pe");

        Assert.NotNull(preview);
        Assert.Equal(2, preview!.AprobadorEmployeeId);
        Assert.Equal([ "erick@ibr.com.pe" ], preview.DestinatariosOriginales);
        Assert.Null(preview.CcOriginal);
        Assert.Null(preview.BccOriginal);
        Assert.Equal("qa@ibr.com.pe", preview.DestinatarioPruebaSugerido);
        Assert.StartsWith("[PRUEBA]", preview.Asunto);
        Assert.Contains("CORREO DE PRUEBA", preview.CuerpoHtml);
        Assert.False(preview.InformeCompleto);
        Assert.Single(preview.Bloqueados);
        Assert.Equal(2, preview.Colaboradores.Count);
        Assert.Contains("[Vacaciones]", preview.Asunto);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(0, await db.VacationAlerts.CountAsync());
        Assert.Equal(0, await db.VacationAlertNotifications.CountAsync());
    }

    [Fact]
    public async Task Simulator_sends_only_to_the_authorized_test_recipient()
    {
        var result = await _simulation.SendTestAsync(new VacationAlertSimulationSendRequest(2, "qa@ibr.com.pe", 99));

        Assert.True(result.Succeeded, result.Error);
        var mail = Assert.Single(_mail.Sent);
        Assert.Equal(["qa@ibr.com.pe"], mail.To);
        Assert.Null(mail.Cc);
        Assert.Null(mail.Bcc);
        Assert.StartsWith("[PRUEBA]", mail.Subject);
        Assert.Contains("CORREO DE PRUEBA", mail.Body);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(0, await db.VacationAlerts.CountAsync());
        Assert.Equal(0, await db.VacationAlertNotifications.CountAsync());
    }

    [Fact]
    public async Task Simulator_rejects_a_test_recipient_outside_authorized_domains()
    {
        var result = await _simulation.SendTestAsync(new VacationAlertSimulationSendRequest(2, "qa@example.com", 99));

        Assert.False(result.Succeeded);
        Assert.Contains("dominio autorizado", result.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_mail.Sent);
    }

    [Fact]
    public async Task Simulator_blocks_test_sending_when_the_switch_is_disabled()
    {
        _alertOptions.PermitirEnvioPrueba = false;

        var preview = await _simulation.PrepareAsync(2, "qa@ibr.com.pe");
        Assert.NotNull(preview);
        Assert.NotNull(preview!.Bloqueo);

        var result = await _simulation.SendTestAsync(new VacationAlertSimulationSendRequest(2, "qa@ibr.com.pe", 99));
        Assert.False(result.Succeeded);
        Assert.Contains("deshabilitado", result.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_mail.Sent);
    }

    [Fact]
    public async Task Approver_options_expose_the_hierarchy_approvers()
    {
        var approvers = await _simulation.GetApproversAsync();

        Assert.Contains(approvers, approver => approver.EmployeeId == 2);
        Assert.Contains(approvers, approver => approver.EmployeeId == 3);
        Assert.DoesNotContain(approvers, approver => approver.EmployeeId == 13);
    }

    private VacationAlertNotificationDispatcher Dispatcher() =>
        new(_factory, _mail, Options.Create(_alertOptions), new FixedClock(Now));

    private static Employee Employee(int id, string name, int? bossId) => new()
    {
        EmployeeId = id,
        CompanyId = 2,
        FullName = name,
        Email = $"user{id}@ibr.com.pe",
        Status = "activo",
        BossId = bossId
    };

    private static VacationPlan Plan(int employeeId, DateOnly start, DateOnly end, bool deleted = false) => new()
    {
        EmployeeId = employeeId,
        FechaInicioPropuesta = start,
        FechaFinPropuesta = end,
        DiasPropuestos = end.DayNumber - start.DayNumber + 1,
        Estado = VacationPlanStatus.Pendiente,
        Origen = VacationPlanOrigin.Aprobador,
        DeletedAt = deleted ? Now.UtcDateTime : null,
        CreatedAt = Now.UtcDateTime,
        UpdatedAt = Now.UtcDateTime
    };

    private static VacationRequest Request(int id, int employeeId, DateOnly start, DateOnly end, string status) => new()
    {
        VacationId = id,
        EmployeeId = employeeId,
        StartDate = start,
        EndDate = end,
        CalendarDays = end.DayNumber - start.DayNumber + 1,
        WorkingDays = end.DayNumber - start.DayNumber + 1,
        Status = status,
        EstadoMapeo = VacationRequestMapeoEstado.Mapeada,
        RequiereAuditoria = false,
        RequestedAt = Now.UtcDateTime,
        CreatedAt = Now.UtcDateTime
    };

    private static VacationLedgerFinal Ledger(
        int employeeId,
        string bagType,
        decimal pending,
        DateOnly? expires,
        decimal accumulated = 0m) => new()
    {
        EmployeeId = employeeId,
        Period = "2025-2026",
        BagType = bagType,
        PendingBalance = pending,
        MaxUseDate = expires,
        AccumulatedDays = accumulated,
        IsCurrent = true
    };

    private sealed class StubLedgerReader(
        IReadOnlyList<VacationLedgerFinal> rows,
        IReadOnlySet<int> blocked) : IPlanningLedgerReader
    {
        public Task<PlanningLedgerSnapshot> LoadAsync(
            IbrDbContext db,
            IReadOnlyCollection<int> employeeIds,
            DateOnly asOf,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new PlanningLedgerSnapshot(
                rows.Where(row => employeeIds.Contains(row.EmployeeId)).ToList(),
                new Dictionary<int, decimal>())
            {
                BlockedEmployees = blocked
            });
    }

    private sealed class CarryPolicyService : IExpiredDaysPolicyService
    {
        public ExpiredDaysPolicy GetForMonth(YearMonth month) => ExpiredDaysPolicy.Carry;

        public void Invalidate()
        {
        }
    }

    private sealed class RecordingMailService : IMailService
    {
        public List<MailRequest> Sent { get; } = [];

        public Task SendAsync(MailRequest request, CancellationToken cancellationToken = default)
        {
            Sent.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class AllowAllPortalAccess : IPortalAccessService
    {
        public Task<bool> CanAccessAsync(int userId, PortalArea area, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }
}
