using Ibr.Application.Auth;
using Ibr.Application.Mail;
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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class VacationAlertOrchestratorServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Periodo = new(2026, 11, 1);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private TestDbContextFactory _factory = null!;
    private VacationAlertOrchestratorService _service = null!;
    private RecordingMailService _mail = null!;
    private StubLedgerReader _ledger = null!;
    private CountingInterceptor _interceptor = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(_interceptor = new CountingInterceptor())
            .Options;
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Peru", IsActive = true });
        _db.Employees.AddRange(
            Employee(1, "Gerente Uno", bossId: null),
            Employee(2, "Jefe Dos", bossId: 1),
            Employee(3, "Jefe Tres", bossId: 1),
            Employee(10, "Crítico Diez", bossId: 2),
            Employee(11, "Alto Once", bossId: 3));

        _db.AppUsers.AddRange(
            new AppUser { UserId = 1, EmployeeId = 1, EmailCorporativo = "gerente@ibr.com.pe", IsActive = true },
            new AppUser { UserId = 2, EmployeeId = 2, EmailCorporativo = "jefe2@ibr.com.pe", IsActive = true },
            new AppUser { UserId = 3, EmployeeId = 3, EmailCorporativo = "jefe3@ibr.com.pe", IsActive = true });

        _db.VacationAlerts.AddRange(
            Alert(1, 2, "jefe2@ibr.com.pe", 10m, 10),
            Alert(2, 3, "jefe3@ibr.com.pe", 5m, 11));

        _db.VacationAlertDetails.AddRange(
            Detail(1, 10, bossId: 2, classification: VacationAlertRiskClass.Critico, days: 10m, planned: 2m, executed: 1m),
            Detail(2, 11, bossId: 3, classification: VacationAlertRiskClass.Alto, days: 5m, planned: 1m, executed: 0m));

        _db.VacationPlans.Add(Plan(10, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 4)));
        _db.VacationRequests.AddRange(
            Request(100, 10, new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 10), "submitted"),
            Request(101, 10, new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 13), "approved"));

        var connection = new IntegrationConnection
        {
            ConnectionName = "Sistema (interno)",
            Provider = IntegrationProvider.Internal,
            BaseUrl = "internal://procesos",
            AuthType = IntegrationAuthType.None,
            SecretKey = "",
            IsEnabled = true,
            CreatedAt = Now.UtcDateTime
        };
        _db.IntegrationConnections.Add(connection);
        await _db.SaveChangesAsync();

        _db.IntegrationEndpoints.AddRange(
            Endpoint(connection.ConnectionId, "vacation-alerts-generate", "0 6 15 * *", autoRun: false, manual: true),
            Endpoint(connection.ConnectionId, "vacation-alerts-send", "0 7 * * 1", autoRun: false, manual: false));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _ledger = new StubLedgerReader(
            [
                Ledger(10, VacationLedgerCategory.Legales, 10m, new DateOnly(2026, 12, 31)),
                Ledger(11, VacationLedgerCategory.Legales, 5m, new DateOnly(2026, 12, 20)),
                Ledger(11, VacationLedgerCategory.Legales, 2m, new DateOnly(2027, 4, 20))
            ],
            blocked: new HashSet<int> { 11 });

        _factory = new TestDbContextFactory(options);
        _mail = new RecordingMailService();
        _interceptor.Reset();
        _service = CreateService(_ledger);
    }

    private VacationAlertOrchestratorService CreateService(IPlanningLedgerReader ledger) =>
        new(
            _factory,
            new FixedClock(Now),
            ledger,
            new CarryPolicyService(),
            _mail,
            Options.Create(new VacationAlertsOptions
            {
                EnvioHabilitado = false,
                PermitirEnvioPrueba = true,
                DominiosAutorizados = ["ibr.com.pe"]
            }),
            new AllowAllWriteGuard(),
            NullLogger<VacationAlertOrchestratorService>.Instance);

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Follow_up_preserves_the_frozen_need_and_updates_current_progress()
    {
        var page = await _service.GetFollowUpAsync(new VacationAlertFollowUpQuery(Periodo));

        Assert.Equal(Periodo, page.Periodo);
        Assert.Equal(15m, page.NecesidadTotal);
        Assert.Equal(4m, page.PlanificadoTotal);
        Assert.Equal(5m, page.RegistradoTotal);
        Assert.Equal(2m, page.AprobadoTotal);
        Assert.Equal(9m, page.CoberturaTotal);
        Assert.Equal(6m, page.PendienteTotal);
        Assert.Equal(60m, page.CumplimientoPorcentaje);
        Assert.Equal(2, page.Aprobadores);
        Assert.Equal(2, page.Colaboradores);
        Assert.Equal(1, page.Criticos);
        Assert.Equal(1, page.Altos);
        Assert.False(page.InformeCompleto);

        var critical = Assert.Single(page.AprobadoresDetalle, approver => approver.AprobadorEmployeeId == 2);
        Assert.True(critical.InformeCompleto);
        Assert.Equal(10m, critical.Necesidad);
        Assert.Equal(9m, critical.Cobertura);
        Assert.Equal(1m, critical.Pendiente);
        var employee = Assert.Single(critical.ColaboradoresDetalle);
        Assert.Equal(10m, employee.Necesidad);
        Assert.Equal(9m, employee.Cobertura);
        Assert.Equal(1m, employee.Pendiente);
        Assert.False(employee.Bloqueado);

        var blocked = Assert.Single(page.AprobadoresDetalle, approver => approver.AprobadorEmployeeId == 3);
        Assert.False(blocked.InformeCompleto);
        Assert.True(Assert.Single(blocked.ColaboradoresDetalle).Bloqueado);
        Assert.Contains(blocked.Observaciones, observation => observation.Code == "ledger_bloqueado");
    }

    [Fact]
    public async Task A_blocked_employee_of_another_approver_does_not_hide_a_complete_report()
    {
        var page = await _service.GetFollowUpAsync(new VacationAlertFollowUpQuery(Periodo));

        var complete = Assert.Single(page.AprobadoresDetalle, approver => approver.AprobadorEmployeeId == 2);
        var incomplete = Assert.Single(page.AprobadoresDetalle, approver => approver.AprobadorEmployeeId == 3);

        Assert.True(complete.InformeCompleto);
        Assert.False(incomplete.InformeCompleto);
        Assert.DoesNotContain(complete.Observaciones, observation => observation.Code == "ledger_bloqueado");
        Assert.Contains(incomplete.Observaciones, observation => observation.Code == "ledger_bloqueado");
    }

    [Fact]
    public async Task Notifications_history_and_reminders_keep_idempotency_and_do_not_send_on_queue()
    {
        var now = Now.UtcDateTime;
        _db.VacationAlertNotifications.Add(new VacationAlertNotification
        {
            AlertId = 1,
            TipoEvento = VacationAlertNotificationEvent.Inicial,
            Destinatario = "jefe2@ibr.com.pe",
            Asunto = "[Vacaciones] Informe de riesgo crítico y alto - Noviembre 2026",
            CuerpoHtml = "<html><body><table><tr><td>detalle</td></tr></table></body></html>",
            Estado = VacationAlertNotificationState.Enviada,
            ProgramadaEl = now,
            EnviadaEl = now,
            Intentos = 1,
            ClaveIdempotencia = "vacaciones-alerta:20261101:Riesgo:2:inicial",
            CreatedAt = now
        });
        await _db.SaveChangesAsync();

        var history = await _service.GetNotificationsAsync(new VacationAlertNotificationsQuery(Periodo));
        var initial = Assert.Single(history.Notificaciones);
        Assert.Equal("jefe2@ibr.com.pe", initial.Destinatario);
        Assert.Equal(VacationAlertNotificationState.Enviada, initial.Estado);

        var preview = await _service.PrepareReminderAsync(1);
        Assert.NotNull(preview);
        Assert.False(preview!.YaExiste);
        Assert.StartsWith("[Vacaciones] Recordatorio", preview.Asunto);
        Assert.Contains("Necesidad original comunicada", preview.CuerpoHtml);

        var queued = await _service.QueueReminderAsync(1, 99);
        Assert.NotNull(queued);
        Assert.False(queued!.YaExiste);
        Assert.NotNull(queued.NotificacionId);

        var duplicate = await _service.QueueReminderAsync(1, 99);
        Assert.NotNull(duplicate);
        Assert.True(duplicate!.YaExiste);

        var reminderCount = await _db.VacationAlertNotifications
            .CountAsync(notification => notification.TipoEvento == VacationAlertNotificationEvent.Recordatorio);
        Assert.Equal(1, reminderCount);
        Assert.Empty(_mail.Sent);
    }

    [Fact]
    public async Task Notification_tests_go_only_to_the_authorized_test_recipient_without_changing_state()
    {
        var now = Now.UtcDateTime;
        _db.VacationAlertNotifications.Add(new VacationAlertNotification
        {
            AlertId = 1,
            TipoEvento = VacationAlertNotificationEvent.Inicial,
            Destinatario = "jefe2@ibr.com.pe",
            Asunto = "[Vacaciones] Informe de riesgo crítico y alto - Noviembre 2026",
            CuerpoHtml = "<html><body><table><tr><td>detalle</td></tr></table></body></html>",
            Estado = VacationAlertNotificationState.Enviada,
            ProgramadaEl = now,
            EnviadaEl = now,
            Intentos = 1,
            ClaveIdempotencia = "vacaciones-alerta:20261101:Riesgo:2:inicial",
            CreatedAt = now
        });
        await _db.SaveChangesAsync();

        var notificationId = await _db.VacationAlertNotifications
            .Where(notification => notification.TipoEvento == VacationAlertNotificationEvent.Inicial)
            .Select(notification => notification.NotificacionId)
            .SingleAsync();

        var result = await _service.SendNotificationTestAsync(notificationId, "qa@ibr.com.pe", 99);
        Assert.True(result.Succeeded, result.Error);
        var mail = Assert.Single(_mail.Sent);
        Assert.Equal(["qa@ibr.com.pe"], mail.To);
        Assert.Null(mail.Cc);
        Assert.Null(mail.Bcc);
        Assert.StartsWith("[PRUEBA]", mail.Subject);
        Assert.Contains("CORREO DE PRUEBA", mail.Body);

        var after = await _db.VacationAlertNotifications
            .AsNoTracking()
            .SingleAsync(notification => notification.NotificacionId == notificationId);
        Assert.Equal(VacationAlertNotificationState.Enviada, after.Estado);
        Assert.Equal(1, after.Intentos);

        var reminderResult = await _service.SendReminderTestAsync(1, "qa@ibr.com.pe", 99);
        Assert.True(reminderResult.Succeeded, reminderResult.Error);
        Assert.Equal(2, _mail.Sent.Count);
        Assert.Contains("Recordatorio manual", _mail.Sent[1].Body);
        Assert.Empty(await _db.VacationAlertNotifications
            .Where(notification => notification.TipoEvento == VacationAlertNotificationEvent.Recordatorio)
            .ToListAsync());
    }

    [Fact]
    public async Task Notification_tests_reject_domains_outside_the_authorized_list()
    {
        var result = await _service.SendReminderTestAsync(1, "qa@example.com", 99);

        Assert.False(result.Succeeded);
        Assert.Contains("dominio autorizado", result.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_mail.Sent);
    }

    [Fact]
    public async Task Configuration_exposes_calendar_and_disabled_automatic_sends()
    {
        var configuration = await _service.GetConfigurationAsync();

        Assert.Equal(VacationAlertCalendar.TimeZoneId, configuration.TimeZoneId);
        Assert.False(configuration.EnvioHabilitado);
        Assert.True(configuration.PermitirEnvioPrueba);
        var planning = Assert.Single(configuration.Calendario, rule => rule.Code == "planificacion");
        Assert.Equal(25, planning.RegularDay);
        Assert.Equal(23, planning.FebruaryDay);
        var registry = Assert.Single(configuration.Calendario, rule => rule.Code == "registro");
        Assert.Equal(30, registry.RegularDay);
        Assert.Equal(28, registry.FebruaryDay);

        Assert.Equal(2, configuration.Endpoints.Count);
        Assert.All(configuration.Endpoints, endpoint => Assert.False(endpoint.AutoRunEnabled));
    }

    [Fact]
    public async Task Follow_up_of_a_large_team_does_not_run_one_query_per_employee()
    {
        var employees = Enumerable.Range(100, 40)
            .Select(index => Employee(index, $"Colaborador {index}", bossId: 2))
            .ToList();
        _db.Employees.AddRange(employees);
        _db.VacationAlertDetails.AddRange(employees.Select(employee => Detail(
            alertId: 1,
            employeeId: employee.EmployeeId,
            bossId: 2,
            classification: VacationAlertRiskClass.Critico,
            days: 1m,
            planned: 0m,
            executed: 0m)));
        await _db.SaveChangesAsync();
        _interceptor.Reset();

        var page = await _service.GetFollowUpAsync(new VacationAlertFollowUpQuery(Periodo));

        Assert.True(page.Colaboradores >= 42);
        Assert.True(_interceptor.Count > 0);
        Assert.True(_interceptor.Count <= 12, $"Se ejecutaron {_interceptor.Count} comandos; se esperaba un número acotado, no uno por colaborador.");
    }

    [Fact]
    public async Task Follow_up_reports_when_the_current_need_differs_from_the_frozen_need()
    {
        _db.Employees.Add(Employee(12, "Cambio Doce", bossId: 2));
        _db.VacationAlertDetails.Add(Detail(
            alertId: 1,
            employeeId: 12,
            bossId: 2,
            classification: VacationAlertRiskClass.Alto,
            days: 5m,
            planned: 0m,
            executed: 0m));
        await _db.SaveChangesAsync();

        var ledger = new StubLedgerReader(
            [
                .. _ledger.Rows,
                Ledger(12, VacationLedgerCategory.Legales, 7m, new DateOnly(2027, 4, 20))
            ],
            blocked: new HashSet<int> { 11 });
        var service = CreateService(ledger);

        var page = await service.GetFollowUpAsync(new VacationAlertFollowUpQuery(Periodo));
        var employee = page.AprobadoresDetalle
            .SelectMany(approver => approver.ColaboradoresDetalle)
            .Single(item => item.EmployeeId == 12);

        Assert.Equal(5m, employee.Necesidad);
        Assert.Contains(employee.Observaciones, observation =>
            observation.Code == "necesidad_actual"
            && observation.Message.Contains("7", StringComparison.Ordinal)
            && observation.Message.Contains("5", StringComparison.Ordinal));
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

    private static VacationAlert Alert(int id, int approverId, string email, decimal need, int employeeId) => new()
    {
        AlertId = id,
        Periodo = Periodo,
        Tipo = VacationAlertType.Riesgo,
        AprobadorEmployeeId = approverId,
        AprobadorEmail = email,
        AprobadorOriginalEmployeeId = approverId,
        AprobadorDesdeEl = Now.UtcDateTime,
        Etapa = VacationAlertStage.Planificacion,
        Estado = VacationAlertState.Abierta,
        DiasRiesgoTotal = need,
        DiasPlanificados = 2m,
        DiasEjecutados = 1m,
        DiasDevengoTotal = 0m,
        FechaInicio = Periodo,
        FechaVencePlan = new DateOnly(2026, 11, 25),
        FechaVenceEjecucion = new DateOnly(2026, 11, 30),
        CreatedAt = Now.UtcDateTime,
        UpdatedAt = Now.UtcDateTime
    };

    private static VacationAlertDetail Detail(
        int alertId,
        int employeeId,
        int bossId,
        string classification,
        decimal days,
        decimal planned,
        decimal executed) => new()
    {
        AlertId = alertId,
        EmployeeId = employeeId,
        BossEmployeeIdActual = bossId,
        Clasificacion = classification,
        DiasRiesgo = days,
        DiasDevengo = 0m,
        DiasPlanificados = planned,
        DiasEjecutados = executed,
        Estado = VacationAlertDetailState.Parcial,
        CreatedAt = Now.UtcDateTime,
        UpdatedAt = Now.UtcDateTime
    };

    private static VacationPlan Plan(int employeeId, DateOnly start, DateOnly end) => new()
    {
        EmployeeId = employeeId,
        FechaInicioPropuesta = start,
        FechaFinPropuesta = end,
        DiasPropuestos = end.DayNumber - start.DayNumber + 1,
        Estado = VacationPlanStatus.Pendiente,
        Origen = VacationPlanOrigin.Aprobador,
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

    private static VacationLedgerFinal Ledger(int employeeId, string bagType, decimal pending, DateOnly? expires) => new()
    {
        EmployeeId = employeeId,
        Period = "2025-2026",
        BagType = bagType,
        PendingBalance = pending,
        MaxUseDate = expires,
        IsCurrent = true
    };

    private static IntegrationEndpoint Endpoint(
        int connectionId,
        string code,
        string cron,
        bool autoRun,
        bool manual) => new()
    {
        ConnectionId = connectionId,
        Code = code,
        Path = code,
        CronExpression = cron,
        TimeZoneId = VacationAlertCalendar.TimeZoneId,
        IsEnabled = true,
        AutoRunEnabled = autoRun,
        AllowManualRun = manual,
        RecoveryPolicy = IntegrationRecoveryPolicy.None,
        PageSize = 100,
        CreatedAt = Now.UtcDateTime
    };

    private sealed class StubLedgerReader(
        IReadOnlyList<VacationLedgerFinal> rows,
        IReadOnlySet<int> blocked) : IPlanningLedgerReader
    {
        public IReadOnlyList<VacationLedgerFinal> Rows { get; } = rows;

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

    private sealed class CountingInterceptor : DbCommandInterceptor
    {
        private int _count;

        public int Count => _count;

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public override InterceptionResult<System.Data.Common.DbDataReader> ReaderExecuting(
            System.Data.Common.DbCommand command,
            CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }

        public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command,
            CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(
            System.Data.Common.DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            System.Data.Common.DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }
}
