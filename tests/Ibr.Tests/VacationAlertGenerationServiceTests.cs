using Ibr.Application.Auth;
using Ibr.Application.Mail;
using Ibr.Application.Portals;
using Ibr.Application.Vacations.Alerts;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations.Alerts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class VacationAlertGenerationServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Periodo = new(2026, 11, 1);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private TestDbContextFactory _factory = null!;
    private VacationAlertGenerationService _service = null!;
    private VacationAlertQueryService _query = null!;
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
            Employee(11, "Crítico Dos", bossId: 2),
            Employee(12, "Devengo Tres", bossId: 3));

        _db.AppUsers.AddRange(
            new AppUser { UserId = 1, EmployeeId = 1, EmailCorporativo = "abraham@ibr.com.pe", IsActive = true },
            new AppUser { UserId = 2, EmployeeId = 2, EmailCorporativo = "erick@ibr.com.pe", IsActive = true },
            new AppUser { UserId = 3, EmployeeId = 3, EmailCorporativo = "ana@ibr.com.pe", IsActive = true });

        _db.IndicatorSnapshots.AddRange(
            Snapshot(10, risk: 20m, devengo: 0m),
            Snapshot(11, risk: 10m, devengo: 0m),
            Snapshot(12, risk: 0m, devengo: 5m));

        _db.VacationPlans.AddRange(
            Plan(10, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15), 15m),
            Plan(11, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 19), 10m),
            Plan(12, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5), 5m));

        _db.VacationRequests.AddRange(
            Request(100, 10, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5), "approved", 5m),
            Request(101, 11, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11), "submitted", 2m),
            Request(102, 12, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5), "pre_approved", 5m));

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _factory = new TestDbContextFactory(options);
        _service = new VacationAlertGenerationService(
            _factory,
            new FixedClock(Now),
            new AllowAllPortalAccess(),
            new AllowAllWriteGuard());
        _query = new VacationAlertQueryService(_factory);
        _mail = new RecordingMailService();
        _alertOptions = new VacationAlertsOptions { EnvioHabilitado = false };
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Dry_run_groups_by_approver_and_does_not_write()
    {
        var result = await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: true));

        Assert.True(result.DryRun);
        Assert.Equal(2, result.AlertasCreadas);
        Assert.Equal(3, result.DetallesCreados);
        Assert.Equal(2, result.NotificacionesPendientes);
        Assert.Empty(result.SinAprobador);

        var risk = Assert.Single(result.Alertas, alert => alert.Tipo == VacationAlertType.Riesgo);
        Assert.Equal(2, risk.AprobadorEmployeeId);
        Assert.Equal("erick@ibr.com.pe", risk.AprobadorEmail);
        Assert.Equal(30m, risk.DiasRiesgoTotal);
        Assert.Equal(25m, risk.DiasPlanificados);
        Assert.Equal(7m, risk.DiasEjecutados);
        Assert.Equal(2, risk.Detalles.Count);
        Assert.All(risk.Detalles, detail => Assert.Equal(VacationAlertType.Riesgo, detail.Clasificacion));

        var devengo = Assert.Single(result.Alertas, alert => alert.Tipo == VacationAlertType.Devengo);
        Assert.Equal(3, devengo.AprobadorEmployeeId);
        Assert.Equal(5m, devengo.DiasDevengoTotal);
        Assert.Equal(5m, devengo.DiasEjecutados);
        Assert.Single(devengo.Detalles);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(0, await db.VacationAlerts.CountAsync());
        Assert.Equal(0, await db.VacationAlertNotifications.CountAsync());
    }

    [Fact]
    public async Task Persisting_is_idempotent_and_queues_the_initial_notification()
    {
        var first = await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: false));

        Assert.Equal(2, first.AlertasCreadas);
        Assert.Equal(2, first.NotificacionesPendientes);

        await using (var db = await _factory.CreateDbContextAsync())
        {
            Assert.Equal(2, await db.VacationAlerts.CountAsync());
            Assert.Equal(3, await db.VacationAlertDetails.CountAsync());

            var notifications = await db.VacationAlertNotifications.ToListAsync();
            Assert.Equal(2, notifications.Count);
            Assert.Contains(notifications, notification => notification.CuerpoHtml.Contains("Uno"));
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

        var riskPage = await _query.GetPageAsync(new VacationAlertsQuery(Periodo), currentEmployeeId: 2, unrestricted: false);
        var risk = Assert.Single(riskPage.Alertas);
        Assert.Equal(VacationAlertType.Riesgo, risk.Tipo);
        Assert.Equal(2, risk.TotalColaboradores);
        Assert.Equal(1, risk.TotalNotificaciones);

        var detail = await _query.GetDetailAsync(risk.AlertId, currentEmployeeId: 2, unrestricted: false);
        Assert.NotNull(detail);
        Assert.Equal(2, detail!.Colaboradores.Count);
        Assert.Single(detail.Notificaciones);
        Assert.Contains("<table", detail.Notificaciones[0].CuerpoHtml);

        var devengoPage = await _query.GetPageAsync(new VacationAlertsQuery(Periodo), currentEmployeeId: 3, unrestricted: false);
        Assert.Single(devengoPage.Alertas);

        var other = await _query.GetPageAsync(new VacationAlertsQuery(Periodo), currentEmployeeId: 1, unrestricted: false);
        Assert.Empty(other.Alertas);

        var admin = await _query.GetPageAsync(new VacationAlertsQuery(Periodo), currentEmployeeId: 0, unrestricted: true);
        Assert.Equal(2, admin.Alertas.Count);
    }
    [Fact]
    public async Task El_despachador_previsualiza_sin_enviar_y_bloquea_si_el_envio_esta_apagado()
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
    public async Task El_despachador_envia_una_sola_vez_por_notificacion_y_marca_Enviada()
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
        var notifications = await db.VacationAlertNotifications.ToListAsync();
        Assert.All(notifications, notification =>
        {
            Assert.Equal(VacationAlertNotificationState.Enviada, notification.Estado);
            Assert.Equal(1, notification.Intentos);
            Assert.NotNull(notification.EnviadaEl);
        });
    }

    [Fact]
    public async Task El_despachador_no_envia_alertas_cerradas_ni_notificaciones_antiguas()
    {
        await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: false));
        await using (var db = await _factory.CreateDbContextAsync())
        {
            foreach (var alert in await db.VacationAlerts.ToListAsync())
            {
                alert.Estado = VacationAlertState.Completada;
            }

            foreach (var notification in await db.VacationAlertNotifications.ToListAsync())
            {
                notification.ProgramadaEl = Now.UtcDateTime.AddDays(-30);
            }

            await db.SaveChangesAsync();
        }

        _alertOptions.EnvioHabilitado = true;
        var dispatcher = Dispatcher();
        var result = await dispatcher.DispatchAsync(new VacationAlertDispatchRequest(DryRun: false));

        Assert.Equal(0, result.Sent);
        Assert.Empty(_mail.Sent);
    }

    private VacationAlertNotificationDispatcher Dispatcher() =>
        new(_factory, _mail, Options.Create(_alertOptions), new FixedClock(Now));

    private sealed class RecordingMailService : IMailService
    {
        public List<MailRequest> Sent { get; } = [];

        public Task SendAsync(MailRequest request, CancellationToken cancellationToken = default)
        {
            Sent.Add(request);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Employee_without_an_active_approver_is_reported_not_silently_dropped()
    {
        _db.Employees.Add(Employee(13, "Sin Jefe", bossId: null));
        _db.IndicatorSnapshots.Add(Snapshot(13, risk: 4m, devengo: 0m));
        await _db.SaveChangesAsync();

        var result = await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: true));

        var unresolved = Assert.Single(result.SinAprobador);
        Assert.Equal(13, unresolved.EmployeeId);
        Assert.Equal(4m, unresolved.DiasRiesgo);
    }

    private static Employee Employee(int id, string name, int? bossId) => new()
    {
        EmployeeId = id,
        CompanyId = 2,
        FullName = name,
        Email = $"user{id}@ibr.com.pe",
        Status = "activo",
        BossId = bossId
    };

    private static IndicatorSnapshot Snapshot(int employeeId, decimal risk, decimal devengo) => new()
    {
        Anio = 2026,
        Mes = 11,
        EmployeeId = employeeId,
        DiasNecesarios = risk,
        DiasNecesariosDevengo = devengo,
        ActualizadoEn = Now.UtcDateTime
    };

    private static VacationPlan Plan(int employeeId, DateOnly start, DateOnly end, decimal days) => new()
    {
        EmployeeId = employeeId,
        FechaInicioPropuesta = start,
        FechaFinPropuesta = end,
        DiasPropuestos = days,
        Estado = "Pendiente",
        CreatedAt = Now.UtcDateTime,
        UpdatedAt = Now.UtcDateTime
    };

    private static VacationRequest Request(
        int id,
        int employeeId,
        DateOnly start,
        DateOnly end,
        string status,
        decimal days) => new()
    {
        VacationId = id,
        EmployeeId = employeeId,
        StartDate = start,
        EndDate = end,
        CalendarDays = days,
        WorkingDays = days,
        Status = status,
        RequestedAt = Now.UtcDateTime,
        CreatedAt = Now.UtcDateTime
    };

    private sealed class AllowAllPortalAccess : IPortalAccessService
    {
        public Task<bool> CanAccessAsync(int userId, PortalArea area, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
