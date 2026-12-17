using Ibr.Application.Auth;
using Ibr.Application.Integrations;
using Ibr.Application.Mail;
using Ibr.Application.Portals;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Alerts;
using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.ManagementGoals;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Integrations;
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
    private FixedClock _clock = null!;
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
            new AppUser { UserId = 3, EmployeeId = 3, EmailCorporativo = "ana@ibr.com.pe", IsActive = true },
            new AppUser { UserId = 99, EmployeeId = 1, EmailCorporativo = "qa@ibr.com.pe", IsActive = true });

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
        _clock = new FixedClock(Now);
        _alertOptions = new VacationAlertsOptions
        {
            EnvioHabilitado = false,
            PermitirEnvioPrueba = true,
            DominiosAutorizados = ["ibr.com.pe"]
        };
        _builder = new VacationAlertReportBuilder(
            _factory,
            _clock,
            new AllowAllPortalAccess(),
            _ledger,
            new CarryPolicyService());
        _service = new VacationAlertGenerationService(
            _factory,
            _clock,
            _builder,
            new AllowAllWriteGuard());
        _query = new VacationAlertQueryService(_factory);
        _mail = new RecordingMailService();
        _simulation = new VacationAlertSimulationService(
            _builder,
            _factory,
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
    public async Task Future_hires_are_excluded_before_ledger_risk_and_approver_blocking()
    {
        await _db.Employees.Where(employee => employee.EmployeeId == 2)
            .ExecuteUpdateAsync(update => update.SetProperty(employee => employee.FullName, "William Alejandro Aleman Pulido"));
        var areli = Employee(26378, "Areli Antuanet Villa Noriega", bossId: 2);
        areli.HireDate = new DateOnly(2026, 12, 18);
        var elizabeth = Employee(26379, "Elizabeth Cristina Polo Almache", bossId: 2);
        elizabeth.HireDate = new DateOnly(2026, 12, 18);
        _db.Employees.AddRange(areli, elizabeth);
        await _db.SaveChangesAsync();

        var ledger = new StubLedgerReader(
            [Ledger(10, VacationLedgerCategory.Legales, 20m, new DateOnly(2027, 1, 15)),
             Ledger(11, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 4, 15))],
            new HashSet<int> { 26378, 26379 });
        var builder = new VacationAlertReportBuilder(
            _factory, _clock, new AllowAllPortalAccess(), ledger, new CarryPolicyService());
        var result = await builder.BuildAsync(Periodo, onlyApproverEmployeeId: 2);

        var william = Assert.Single(result.Aprobadores);
        Assert.Equal("William Alejandro Aleman Pulido", william.AprobadorNombre);
        Assert.Empty(william.Bloqueados);
        Assert.DoesNotContain(26378, ledger.LastEmployeeIds);
        Assert.DoesNotContain(26379, ledger.LastEmployeeIds);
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
        Assert.Equal(0m, erick.DiasRegistrados);
        Assert.Equal(0m, erick.DiasAprobados);
        Assert.Equal(11m, erick.CoberturaRiesgo);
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
    public async Task Generation_job_request_can_create_only_selected_authorized_approvers()
    {
        var result = await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: false, AprobadorEmployeeIds: [2]));
        Assert.Equal(1, result.AlertasCreadas);
        Assert.Equal(2, Assert.Single(result.Alertas).AprobadorEmployeeId);
        var generatedApprovers = await _db.VacationAlerts.Select(alert => alert.AprobadorEmployeeId).ToArrayAsync();
        Assert.Equal(new[] { 2 }, generatedApprovers);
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
    public async Task Dispatcher_sends_only_confirmed_ids_and_leaves_other_pending_rows_untouched()
    {
        await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: false));
        _alertOptions.EnvioHabilitado = true;
        var dispatcher = Dispatcher();
        await using var db = await _factory.CreateDbContextAsync();
        var chosenId = await db.VacationAlertNotifications.OrderBy(item => item.NotificacionId).Select(item => item.NotificacionId).FirstAsync();
        var result = await dispatcher.DispatchAsync(new VacationAlertDispatchRequest(false, 100, [chosenId]));
        Assert.Equal(1, result.Eligible);
        Assert.Equal(1, result.Sent);
        Assert.Single(_mail.Sent);
        Assert.Null(_mail.Sent[0].Cc);
        Assert.Null(_mail.Sent[0].Bcc);
        Assert.Equal(VacationAlertNotificationState.Pendiente,
            await db.VacationAlertNotifications.Where(item => item.NotificacionId != chosenId).Select(item => item.Estado).SingleAsync());
    }

    [Fact]
    public async Task Dispatcher_does_not_reclaim_an_expired_sending_claim_with_ambiguous_outcome()
    {
        await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, DryRun: false));
        _alertOptions.EnvioHabilitado = true;
        await using (var db = await _factory.CreateDbContextAsync())
        {
            await db.VacationAlertNotifications.OrderBy(item => item.NotificacionId).Take(1)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Estado, VacationAlertNotificationState.Enviando)
                    .SetProperty(item => item.ProximoIntentoEl, Now.UtcDateTime.AddMinutes(-1)));
        }
        var result = await Dispatcher().DispatchAsync(new VacationAlertDispatchRequest(false));
        Assert.Equal(1, result.Eligible);
        Assert.Equal(1, result.Sent);
        Assert.Single(_mail.Sent);
        await using var verify = await _factory.CreateDbContextAsync();
        Assert.Equal(VacationAlertNotificationState.Enviando,
            await verify.VacationAlertNotifications.OrderBy(item => item.NotificacionId).Select(item => item.Estado).FirstAsync());
    }

    [Fact]
    public async Task Integration_job_keeps_automatic_sending_blocked_even_when_mail_switch_is_on()
    {
        await _service.GenerateAsync(new VacationAlertGenerationRequest(Periodo, false));
        _alertOptions.EnvioHabilitado = true;
        var job = new VacationAlertsSendJob(Dispatcher(), Options.Create(_alertOptions));
        var context = new IntegrationJobContext(1, 1, IntegrationProvider.Internal, VacationAlertsSendJob.JobCode,
            "", 100, null, TriggerType: IntegrationTrigger.Cron);

        var result = await job.RunAsync(context, CancellationToken.None);

        Assert.Contains("automático", result.Notes!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_mail.Sent);
        await using var db = await _factory.CreateDbContextAsync();
        Assert.All(await db.VacationAlertNotifications.ToListAsync(), notification =>
            Assert.Equal(VacationAlertNotificationState.Pendiente, notification.Estado));
    }

    [Fact]
    public async Task Confirmed_provider_failure_requires_administrative_retry_and_keeps_frozen_pdf()
    {
        _alertOptions.EnvioHabilitado = true;
        using var fixture = await CreateOfficialBatchFixtureAsync();
        fixture.Mail.FailWith = new MailDeliveryException("Rejected", 503);
        await fixture.Generation.GenerateAsync(new VacationAlertGenerationRequest(Periodo, false));
        int notificationId;
        await using (var db = await fixture.Factory.CreateDbContextAsync())
            notificationId = await db.VacationAlertNotifications.OrderBy(item => item.NotificacionId).Select(item => item.NotificacionId).FirstAsync();
        var first = await fixture.Dispatcher.DispatchAsync(new VacationAlertDispatchRequest(false, 1, [notificationId]));
        Assert.Equal(1, first.Failed);
        await using (var db = await fixture.Factory.CreateDbContextAsync())
            Assert.StartsWith("CONFIRMADO:", await db.VacationAlertNotifications.Where(item => item.NotificacionId == notificationId).Select(item => item.Error).SingleAsync());

        var retried = await fixture.Batch.RetryConfirmedFailuresAsync([notificationId], 99);
        Assert.Equal(1, retried.Sent);
        Assert.Equal(2, fixture.Mail.Attempts.Count);
        Assert.Equal(Assert.Single(fixture.Mail.Attempts[0].Attachments!, item => item.ContentType == "application/pdf").Content,
            Assert.Single(fixture.Mail.Attempts[1].Attachments!, item => item.ContentType == "application/pdf").Content);
        Assert.Null(fixture.Mail.Attempts[1].Cc);
        Assert.Null(fixture.Mail.Attempts[1].Bcc);
    }

    [Fact]
    public async Task Ambiguous_provider_result_is_not_retried_and_requires_review()
    {
        _alertOptions.EnvioHabilitado = true;
        using var fixture = await CreateOfficialBatchFixtureAsync();
        fixture.Mail.FailWith = new InvalidOperationException("Connection closed after sending request");
        await fixture.Generation.GenerateAsync(new VacationAlertGenerationRequest(Periodo, false));
        int notificationId;
        await using (var db = await fixture.Factory.CreateDbContextAsync())
            notificationId = await db.VacationAlertNotifications.OrderBy(item => item.NotificacionId).Select(item => item.NotificacionId).FirstAsync();
        await fixture.Dispatcher.DispatchAsync(new VacationAlertDispatchRequest(false, 1, [notificationId]));
        string? error;
        await using (var db = await fixture.Factory.CreateDbContextAsync())
            error = await db.VacationAlertNotifications.Where(item => item.NotificacionId == notificationId).Select(item => item.Error).SingleAsync();
        Assert.StartsWith("AMBIGUO:", error);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Batch.RetryConfirmedFailuresAsync([notificationId], 99));
        Assert.Single(fixture.Mail.Attempts);
    }

    [Fact]
    public async Task Official_batch_sends_only_the_reviewed_recipient_and_reports_exclusions()
    {
        _ledger.ClearBlocked();
        _alertOptions.EnvioHabilitado = true;
        using var fixture = await CreateOfficialBatchFixtureAsync();
        var batch = fixture.Batch;
        var directory = await batch.GetRecipientsAsync(Periodo);
        Assert.Equal(2, directory.Recipients.Count);
        var selected = directory.Recipients[0];
        var excluded = directory.Recipients[1];

        var review = await batch.PrepareAsync(Periodo, [selected.ApproverEmployeeId], [excluded.ApproverEmployeeId], 99);
        Assert.Equal(1, review.Selected);
        Assert.Equal(1, review.Excluded);
        var preview = await batch.GetRecipientPreviewAsync(review.ConfirmationToken, selected.ApproverEmployeeId, 99);
        Assert.NotNull(preview);
        Assert.Equal(selected.Email, preview!.RecipientEmail);
        Assert.NotEmpty(Convert.FromBase64String(preview.PdfBase64));
        var result = await batch.ConfirmAndSendAsync(review.ConfirmationToken, 99);
        Assert.Equal(1, result.Sent);
        var mail = Assert.Single(fixture.Mail.Sent);
        Assert.Equal([selected.Email], mail.To);
        Assert.Null(mail.Cc);
        Assert.Null(mail.Bcc);
        Assert.Contains(mail.Attachments!, item => item.ContentType == "application/pdf");
        await using var verify = await fixture.Factory.CreateDbContextAsync();
        Assert.Equal(VacationAlertNotificationState.Enviada,
            await verify.VacationAlertNotifications.Select(item => item.Estado).SingleAsync());
    }

    [Fact]
    public async Task Official_batch_uses_max_per_run_and_reports_total_progress_without_duplicate_sends()
    {
        _ledger.ClearBlocked();
        _alertOptions.EnvioHabilitado = true;
        _alertOptions.MaxPorCorrida = 1;
        using var fixture = await CreateOfficialBatchFixtureAsync();
        var batch = fixture.Batch;
        var directory = await batch.GetRecipientsAsync(Periodo);
        var ids = directory.Recipients.Select(row => row.ApproverEmployeeId).ToArray();
        var review = await batch.PrepareAsync(Periodo, ids, [], 99);
        foreach (var id in ids)
            Assert.NotNull(await batch.GetRecipientPreviewAsync(review.ConfirmationToken, id, 99));
        await fixture.Generation.GenerateAsync(new VacationAlertGenerationRequest(Periodo, false, ids));
        await using var db = await fixture.Factory.CreateDbContextAsync();
        var notificationIds = await db.VacationAlertNotifications.OrderBy(item => item.NotificacionId)
            .Select(item => item.NotificacionId).ToArrayAsync();
        var results = new List<VacationAlertDispatchResult>();
        foreach (var notificationId in notificationIds)
            results.Add(await fixture.Dispatcher.DispatchAsync(new VacationAlertDispatchRequest(false, 1, [notificationId])));
        Assert.Equal(ids.Length, results.Sum(item => item.Sent));
        Assert.Equal(ids.Length, fixture.Mail.Sent.Count);
        Assert.All(fixture.Mail.Sent, mail =>
        {
            Assert.Single(mail.To);
            Assert.Null(mail.Cc);
            Assert.Null(mail.Bcc);
            Assert.Contains(mail.Attachments!, attachment => attachment.ContentType == "application/pdf");
        });
        Assert.All(await db.VacationAlertNotifications.ToListAsync(), item => Assert.Equal(VacationAlertNotificationState.Enviada, item.Estado));
    }

    [Fact]
    public async Task Official_batch_blocks_when_hierarchy_changes_after_review()
    {
        _ledger.ClearBlocked();
        _alertOptions.EnvioHabilitado = true;
        using var fixture = await CreateOfficialBatchFixtureAsync();
        var batch = fixture.Batch;
        var directory = await batch.GetRecipientsAsync(Periodo);
        var recipient = directory.Recipients.Single(row => row.ApproverEmployeeId == 2);
        var excluded = directory.Recipients.Where(row => row.ApproverEmployeeId != recipient.ApproverEmployeeId).Select(row => row.ApproverEmployeeId).ToArray();
        var review = await batch.PrepareAsync(Periodo, [recipient.ApproverEmployeeId], excluded, 99);
        await using (var db = await fixture.Factory.CreateDbContextAsync())
        {
            await db.Employees.Where(employee => employee.EmployeeId == 10)
                .ExecuteUpdateAsync(setters => setters.SetProperty(employee => employee.BossId, 3));
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.ConfirmAndSendAsync(review.ConfirmationToken, 99));
        Assert.Empty(fixture.Mail.Sent);
        await using var verify = await fixture.Factory.CreateDbContextAsync();
        Assert.Empty(await verify.VacationAlerts.ToListAsync());
    }

    private async Task<OfficialBatchFixture> CreateOfficialBatchFixtureAsync()
    {
        var connectionString = $"Data Source=IbrVacationBatch_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        var anchor = new SqliteConnection(connectionString);
        await anchor.OpenAsync();
        _connection.BackupDatabase(anchor);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connectionString).Options;
        var factory = new TestDbContextFactory(options);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var connection = new IntegrationConnection
            {
                ConnectionName = "Vacation batch test",
                Provider = IntegrationProvider.Internal,
                BaseUrl = "",
                AuthType = IntegrationAuthType.None,
                SecretKey = "",
                IsEnabled = true,
                CreatedAt = Now.UtcDateTime
            };
            connection.Endpoints.Add(new IntegrationEndpoint
            {
                Code = "vacation-alerts-send",
                Path = "",
                IsEnabled = true,
                AllowManualRun = false,
                AutoRunEnabled = false,
                CreatedAt = Now.UtcDateTime
            });
            db.IntegrationConnections.Add(connection);
            await db.SaveChangesAsync();
        }
        var builder = new VacationAlertReportBuilder(factory, _clock, new AllowAllPortalAccess(), _ledger, new CarryPolicyService());
        var generation = new VacationAlertGenerationService(factory, _clock, builder, new AllowAllWriteGuard());
        var mail = new RecordingMailService();
        var dispatcher = new VacationAlertNotificationDispatcher(factory, mail, Options.Create(_alertOptions), _clock);
        var batch = new VacationAlertOfficialBatchService(factory, builder, generation, dispatcher,
            Options.Create(_alertOptions), _clock, new AllowAllWriteGuard(), NullLogger<VacationAlertOfficialBatchService>.Instance);
        return new OfficialBatchFixture(anchor, factory, mail, generation, dispatcher, batch);
    }

    private sealed class OfficialBatchFixture(SqliteConnection anchor, TestDbContextFactory factory, RecordingMailService mail,
        VacationAlertGenerationService generation, VacationAlertNotificationDispatcher dispatcher,
        VacationAlertOfficialBatchService batch) : IDisposable
    {
        public TestDbContextFactory Factory { get; } = factory;
        public RecordingMailService Mail { get; } = mail;
        public VacationAlertGenerationService Generation { get; } = generation;
        public VacationAlertNotificationDispatcher Dispatcher { get; } = dispatcher;
        public VacationAlertOfficialBatchService Batch { get; } = batch;

        public void Dispose() => anchor.Dispose();
    }

    [Fact]
    public async Task Simulator_builds_branded_preview_without_creating_alerts_and_limits_recipient_to_active_user()
    {
        var preview = await _simulation.PrepareAsync(2, 99);

        Assert.NotNull(preview);
        Assert.Equal(2, preview!.AprobadorEmployeeId);
        Assert.Equal([ "erick@ibr.com.pe" ], preview.DestinatariosOriginales);
        Assert.Null(preview.CcOriginal);
        Assert.Null(preview.BccOriginal);
        Assert.Equal("qa@ibr.com.pe", preview.DestinatarioPruebaSugerido);
        Assert.StartsWith("[SIMULACIÓN]", preview.Asunto);
        Assert.Contains("¡Hola, Erick Jefe!", preview.CuerpoHtml);
        Assert.Contains("Soy Ibri, tu asistente de iBr", preview.CuerpoHtml);
        Assert.Contains("SIMULACIÓN", preview.CuerpoHtml);
        Assert.Contains("cid:ibr-ekos-logo", preview.CuerpoHtml);
        Assert.Contains("cid:ibri-assistant", preview.CuerpoHtml);
        Assert.Contains("data:image/png;base64,", preview.CuerpoHtmlVistaPrevia);
        var previewImage = 0;
        var normalizedPreview = System.Text.RegularExpressions.Regex.Replace(
            preview.CuerpoHtmlVistaPrevia,
            @"src=""data:image/png;base64,[^""]+""",
            _ => previewImage++ == 0 ? @"src=""cid:ibr-ekos-logo""" : @"src=""cid:ibri-assistant""");
        Assert.Equal(2, previewImage);
        Assert.Equal(preview.CuerpoHtml, normalizedPreview);
        Assert.StartsWith("JVBER", preview.PdfBase64);
        Assert.Contains("Montserrat", System.Text.Encoding.ASCII.GetString(Convert.FromBase64String(preview.PdfBase64)));
        Assert.False(preview.InformeCompleto);
        Assert.Single(preview.Bloqueados);
        Assert.Equal(2, preview.Colaboradores.Count);
        Assert.Contains("[Vacaciones]", preview.Asunto);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(0, await db.VacationAlerts.CountAsync());
        Assert.Equal(0, await db.VacationAlertNotifications.CountAsync());
    }

    [Fact]
    public async Task Official_quarterly_snapshot_adds_employee_outside_the_rolling_risk_matrix()
    {
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.Employees.Add(Employee(15, "Necesidad trimestral", bossId: 2));
            db.IndicatorSnapshots.Add(new IndicatorSnapshot
            {
                Anio = 2026,
                Mes = 11,
                CicloHito = "apertura",
                VersionCalculo = 2,
                CapturaVersion = 1,
                EmployeeId = 15,
                DiasNecesarios = 8m,
                DiasNecesariosVencidos = 2m,
                DiasNecesariosPorVencer = 6m,
                SaldoDisponible = 3m,
                DiasEjecutados = 1m,
                DiasNecesariosOperativoCarry = 9m,
                ActualizadoEn = Now.UtcDateTime
            });
            await db.SaveChangesAsync();
        }

        var report = await _builder.BuildAsync(Periodo, onlyApproverEmployeeId: 2);
        var erick = Assert.Single(report.Aprobadores);
        var employee = Assert.Single(erick.Colaboradores, item => item.EmployeeId == 15);

        Assert.Equal(8m, employee.NecesidadTrimestral!.Necesidad);
        Assert.Equal(2m, employee.NecesidadTrimestral.Vencido);
        Assert.Equal(6m, employee.NecesidadTrimestral.PorVencer);
        Assert.Equal(5m, employee.NecesidadTrimestral.Cobertura);
        Assert.Equal(1m, employee.NecesidadTrimestral.Ejecutado);
        Assert.Equal(9m, employee.NecesidadTrimestral.CarryOperativo);
        Assert.Equal(new DateOnly(2026, 11, 1), employee.NecesidadTrimestral.Inicio);
    }

    [Fact]
    public async Task Pending_approval_is_included_without_risk_and_no_missing_quarter_section_is_rendered()
    {
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.Employees.Add(Employee(15, "Solicitud pendiente", bossId: 2));
            db.VacationPlans.Add(Plan(15, new DateOnly(2027, 1, 10), new DateOnly(2027, 1, 12)));
            var request = Request(102, 15, new DateOnly(2027, 1, 10), new DateOnly(2027, 1, 12), "submitted");
            request.CalendarDays = 2.5m;
            request.RequiereAuditoria = true;
            request.EstadoMapeo = VacationRequestMapeoEstado.Corte;
            db.VacationRequests.Add(request);
            await db.SaveChangesAsync();
        }

        var result = await _builder.BuildAsync(Periodo, onlyApproverEmployeeId: 2);
        var report = Assert.Single(result.Aprobadores);
        var employee = Assert.Single(report.Colaboradores, item => item.EmployeeId == 15);
        var action = Assert.Single(employee.Acciones);
        Assert.Equal([102], action.VacationIds);
        Assert.Single(action.PlanIds);
        Assert.Equal(2.5m, action.Dias);
        Assert.True(action.RequiereConciliacion);
        Assert.False(report.NecesidadTrimestralDisponible);
        Assert.False(report.InformeCompleto);

        var payload = VacationAlertPdfPayloadCodec.Extract(report.CuerpoHtml);
        Assert.DoesNotContain("Necesidad de vacaciones del trimestre", payload.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Sin foto", payload.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Carry operativo", payload.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("max-width:800px", payload.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Requiere revisión", payload.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("10/01/2027–12/01/2027", payload.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("#102", payload.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("solicitud Buk 102", payload.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Los saldos más antiguos se priorizan primero", payload.Html, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(payload.Pdf!));
    }

    [Fact]
    public async Task Past_preapproved_request_remains_covered_and_is_reported_for_status_regularization()
    {
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.Employees.Add(Employee(15, "Preaprobada fuera de fecha", bossId: 2));
            foreach (var (requestId, start, end) in new[]
            {
                (103, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 2)),
                (104, new DateOnly(2026, 12, 17), new DateOnly(2026, 12, 17)),
                (105, new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 3))
            })
            {
                var plan = Plan(15, start, end);
                plan.SolicitudId = requestId;
                plan.Origen = VacationPlanOrigin.BukIncorporado;
                db.VacationPlans.Add(plan);
                db.VacationRequests.Add(Request(requestId, 15, start, end,
                    requestId == 105 ? "approved" : "pre_approved"));
            }

            await db.SaveChangesAsync();
        }

        var builder = new VacationAlertReportBuilder(
            _factory,
            _clock,
            new AllowAllPortalAccess(),
            new StubLedgerReader(
                [Ledger(15, VacationLedgerCategory.Legales, 20m, new DateOnly(2027, 1, 15))],
                new HashSet<int>()),
            new CarryPolicyService());
        var result = await builder.BuildAsync(Periodo, onlyApproverEmployeeId: 2);
        var report = Assert.Single(result.Aprobadores);
        var employee = Assert.Single(report.Colaboradores, item => item.EmployeeId == 15);

        Assert.Equal(20m, employee.Risk.DiasRiesgo);
        Assert.Equal(2m, employee.Risk.DiasPlanificadosValidos);
        Assert.Equal(2m, employee.Risk.CoberturaUnica);
        Assert.Equal(2m, employee.Risk.DiasRegistradosBuk);
        Assert.Equal(18m, employee.Risk.DiasPendientes);
        Assert.Equal(3, employee.Acciones.Count);

        var past = Assert.Single(employee.Acciones, action => action.Inicio == new DateOnly(2026, 11, 2));
        Assert.Equal([103], past.VacationIds);
        Assert.False(past.RequiereConciliacion);
        Assert.True(past.PendienteFueraFecha);
        Assert.False(past.DescansoCompletado);

        var future = Assert.Single(employee.Acciones, action => action.Inicio == new DateOnly(2026, 12, 17));
        Assert.Equal([104], future.VacationIds);
        Assert.False(future.RequiereConciliacion);
        Assert.False(future.PendienteFueraFecha);

        var completed = Assert.Single(employee.Acciones, action => action.Inicio == new DateOnly(2026, 11, 3));
        Assert.Equal([105], completed.VacationIds);
        Assert.True(completed.DescansoCompletado);
        Assert.False(completed.PendienteFueraFecha);

        var html = VacationAlertPdfPayloadCodec.Extract(report.CuerpoHtml).Html;
        Assert.Contains("Solicitud pendiente fuera de fecha. Confirma si el colaborador disfrutó las vacaciones y regulariza su estado en Buk.", html, StringComparison.Ordinal);
        Assert.Contains("Preaprobada en Buk", html, StringComparison.Ordinal);
        Assert.Contains("Pendiente de aprobación", html, StringComparison.Ordinal);
        Assert.Contains("Aprobada y gozada", html, StringComparison.Ordinal);
        Assert.Contains("https://ibr.pe/control-vacaciones/dashboard", html, StringComparison.Ordinal);
        Assert.DoesNotContain("localhost", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Simulator_sends_frozen_html_and_pdf_only_to_the_authenticated_users_own_address()
    {
        _alertOptions.PortalUrl = "http://localhost:5231";
        var preview = await _simulation.PrepareAsync(2, 99);
        Assert.Contains("https://ibr.pe/control-vacaciones/dashboard", preview!.CuerpoHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("localhost", preview.CuerpoHtml, StringComparison.OrdinalIgnoreCase);
        var result = await _simulation.SendTestAsync(new VacationAlertSimulationSendRequest(preview!.PreviewId, 99));

        Assert.True(result.Succeeded, result.Error);
        var mail = Assert.Single(_mail.Sent);
        Assert.Equal(["qa@ibr.com.pe"], mail.To);
        Assert.Null(mail.Cc);
        Assert.Null(mail.Bcc);
        Assert.StartsWith("[SIMULACIÓN]", mail.Subject);
        Assert.Equal(preview.CuerpoHtml, mail.Body);
        Assert.Contains("SIMULACIÓN", mail.Body);
        Assert.Contains("Soy Ibri, tu asistente de iBr", mail.Body);
        Assert.Equal("application/pdf", Assert.Single(mail.Attachments!, item => item.ContentType == "application/pdf").ContentType);
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(mail.Attachments!.Single(item => item.ContentType == "application/pdf").Content));
        Assert.Equal("ibr-ekos-logo", Assert.Single(mail.Attachments!, item => item.ContentId == "ibr-ekos-logo").ContentId);
        Assert.Equal("ibri-assistant", Assert.Single(mail.Attachments!, item => item.ContentId == "ibri-assistant").ContentId);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(0, await db.VacationAlerts.CountAsync());
        Assert.Equal(0, await db.VacationAlertNotifications.CountAsync());
    }

    [Fact]
    public async Task Simulator_refuses_preview_when_the_authenticated_users_email_is_not_authorized()
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.AppUsers.Add(new AppUser { UserId = 98, EmployeeId = 2, EmailCorporativo = "qa@example.com", IsActive = true });
        await db.SaveChangesAsync();
        var preview = await _simulation.PrepareAsync(2, 98);
        Assert.NotNull(preview);
        Assert.NotNull(preview!.Bloqueo);
        var result = await _simulation.SendTestAsync(new VacationAlertSimulationSendRequest(preview.PreviewId, 98));

        Assert.False(result.Succeeded);
        Assert.Contains("correo corporativo", preview.Bloqueo!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_mail.Sent);
    }

    [Fact]
    public async Task Simulator_blocks_test_sending_when_the_switch_is_disabled()
    {
        _alertOptions.PermitirEnvioPrueba = false;

        var preview = await _simulation.PrepareAsync(2, 99);
        Assert.NotNull(preview);
        Assert.NotNull(preview!.Bloqueo);

        var result = await _simulation.SendTestAsync(new VacationAlertSimulationSendRequest(preview.PreviewId, 99));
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

    [Fact]
    public async Task Approver_scope_uses_an_authorized_account_at_the_same_level_without_expanding_to_other_teams()
    {
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.AppUsers.Add(new AppUser
            {
                UserId = 20,
                EmployeeId = 2,
                EmailCorporativo = "erick.alt@ibr.com.pe",
                IsActive = true
            });
            await db.SaveChangesAsync();
        }

        var builder = new VacationAlertReportBuilder(
            _factory,
            _clock,
            new SelectedPortalAccess(20, 3),
            _ledger,
            new CarryPolicyService());

        var reports = await builder.BuildAsync(Periodo, onlyApproverEmployeeId: 2);
        var erick = Assert.Single(reports.Aprobadores);

        Assert.Equal("erick.alt@ibr.com.pe", erick.AprobadorEmail);
        Assert.Equal([10, 11], erick.Colaboradores.Select(item => item.EmployeeId).Order().ToArray());
        Assert.DoesNotContain(erick.Colaboradores, item => item.EmployeeId == 12);
    }

    [Fact]
    public async Task Approver_report_reuses_planning_hierarchy_and_never_assigns_self_or_indirect_approval()
    {
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.Employees.AddRange(
                Employee(15, "Marcia directa", bossId: 2),
                Employee(16, "Charlotte responsable", bossId: 2),
                Employee(17, "Marcell indirecto", bossId: 16));
            db.AppUsers.Add(new AppUser { UserId = 16, EmployeeId = 16, EmailCorporativo = "charlotte@ibr.com.pe", IsActive = true });
            db.VacationRequests.AddRange(
                Request(102, 2, new DateOnly(2027, 1, 10), new DateOnly(2027, 1, 12), "submitted"),
                Request(103, 17, new DateOnly(2027, 2, 10), new DateOnly(2027, 2, 12), "submitted"));
            await db.SaveChangesAsync();
        }

        var builder = new VacationAlertReportBuilder(
            _factory,
            _clock,
            new AllowAllPortalAccess(),
            new StubLedgerReader(
                [
                    Ledger(2, VacationLedgerCategory.Legales, 22m, new DateOnly(2027, 1, 15)),
                    Ledger(10, VacationLedgerCategory.Legales, 20m, new DateOnly(2027, 1, 15)),
                    Ledger(11, VacationLedgerCategory.Legales, 16m, new DateOnly(2027, 4, 15)),
                    Ledger(15, VacationLedgerCategory.Legales, 30m, new DateOnly(2027, 4, 15)),
                    Ledger(17, VacationLedgerCategory.Legales, 27m, new DateOnly(2027, 4, 15))
                ],
                new HashSet<int>()),
            new CarryPolicyService());

        var result = await builder.BuildAsync(Periodo, onlyApproverEmployeeId: 2);
        var erick = Assert.Single(result.Aprobadores);
        var personal = Assert.Single(erick.Colaboradores, item => item.EmployeeId == 2);
        var direct = Assert.Single(erick.Colaboradores, item => item.EmployeeId == 15);
        var indirect = Assert.Single(erick.Colaboradores, item => item.EmployeeId == 17);

        Assert.Equal("Tu situación vacacional", personal.Seccion);
        Assert.Equal(22m, personal.Risk.DiasRiesgo);
        Assert.False(personal.PuedeAprobar);
        Assert.Equal("Tu equipo directo", direct.Seccion);
        Assert.True(direct.PuedeAprobar);
        Assert.Equal("Equipos bajo tu supervisión", indirect.Seccion);
        Assert.Equal("Charlotte responsable", indirect.ResponsableDirectoNombre);
        Assert.False(indirect.PuedeAprobar);
        Assert.Contains("Solicita a Charlotte responsable", erick.CuerpoHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("completa su aprobación en Buk", erick.CuerpoHtml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Management_goal_does_not_discount_a_goce_already_posted_to_the_ledger()
    {
        var asOf = new DateOnly(2026, 11, 25);
        await _db.VacationPlans
            .Where(item => item.EmployeeId == 10 && item.DeletedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.DeletedAt, Now.UtcDateTime));
        var request = Request(104, 10, asOf, asOf, "approved");
        var plan = Plan(10, asOf, asOf);
        plan.Estado = VacationPlanStatus.Confirmado;
        plan.SolicitudId = request.VacationId;

        _db.VacationDefinitions.Add(new VacationDefinition
        {
            DefinitionId = 8,
            Code = "general",
            Name = "Vacaciones generales",
            VacationTypeCode = VacationDefinition.TipoLegales
        });
        foreach (var employeeId in new[] { 2, 10, 11, 14 })
        {
            _db.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = employeeId,
                VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2026, 1, 1),
                EarnedDays = 30m,
                ExpirationDate = new DateOnly(2027, 12, 31)
            });
        }
        _db.VacationRequests.Add(request);
        _db.VacationPlans.Add(plan);
        var movement = new VacationMovement
        {
            EmployeeId = 10,
            Type = VacationMovementType.Goce,
            Bag = VacationMovementBag.Legales,
            Period = "2026-2027",
            Date = asOf,
            Days = -1m,
            State = VacationMovementState.Vigente
        };
        _db.VacationMovements.Add(movement);
        await _db.SaveChangesAsync();
        _db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = request.VacationId,
            MovementId = movement.Id,
            Bag = VacationMovementBag.Legales,
            Period = "2026-2027",
            Days = 1m
        });
        await _db.SaveChangesAsync();

        var builder = new VacationAlertReportBuilder(
            _factory,
            _clock,
            new AllowAllPortalAccess(),
            new StubLedgerReader(
                [Ledger(10, VacationLedgerCategory.Legales, 20m, new DateOnly(2027, 1, 15)),
                 Ledger(11, VacationLedgerCategory.Legales, 10m, new DateOnly(2027, 4, 15))],
                new HashSet<int> { 14 }),
            new CarryPolicyService());

        var report = await builder.BuildAsync(
            Periodo,
            new[] { 2 },
            scenarioRate: new VacationManagementGoalRateVersion(
                "test", new DateOnly(2026, 11, 15), 0.55m));
        var goal = Assert.Single(report.Aprobadores).ObjetivoGestion!;
        var employeeRisk = Assert.Single(report.Aprobadores[0].Colaboradores, item => item.EmployeeId == 10).Risk;

        Assert.Equal(20m, employeeRisk.DiasRiesgo);
        Assert.Equal(0m, employeeRisk.CoberturaUnica);
        Assert.Equal(20m, employeeRisk.DiasPendientes);
        Assert.Equal(20m, goal.PriorityGrossDays);
        Assert.Equal(0m, goal.PriorityCoveredDays);
        Assert.Equal(20m, goal.PriorityGapDays);
        Assert.Equal(20m, goal.PendingPlanningDays);
    }

    private VacationAlertNotificationDispatcher Dispatcher() =>
        new(_factory, _mail, Options.Create(_alertOptions), _clock);

    private static Employee Employee(int id, string name, int? bossId) => new()
    {
        EmployeeId = id,
        CompanyId = 2,
        FullName = name,
        Email = $"user{id}@ibr.com.pe",
        Status = "activo",
        BossId = bossId,
        DiasVacacionesAnuales = 30m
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
        public IReadOnlyCollection<int> LastEmployeeIds { get; private set; } = [];

        public void ClearBlocked()
        {
            if (blocked is HashSet<int> values) values.Clear();
        }

        public Task<PlanningLedgerSnapshot> LoadAsync(
            IbrDbContext db,
            IReadOnlyCollection<int> employeeIds,
            DateOnly asOf,
            CancellationToken cancellationToken = default) =>
            LoadSnapshotAsync(employeeIds);

        private Task<PlanningLedgerSnapshot> LoadSnapshotAsync(IReadOnlyCollection<int> employeeIds)
        {
            LastEmployeeIds = employeeIds.ToArray();
            return Task.FromResult(new PlanningLedgerSnapshot(
                rows.Where(row => employeeIds.Contains(row.EmployeeId)).ToList(),
                new Dictionary<int, decimal>())
            {
                BlockedEmployees = blocked
            });
        }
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
        public List<MailRequest> Attempts { get; } = [];
        public Exception? FailWith { get; set; }

        public Task SendAsync(MailRequest request, CancellationToken cancellationToken = default)
        {
            Attempts.Add(request);
            if (FailWith is { } failure)
            {
                FailWith = null;
                throw failure;
            }
            Sent.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        public List<T> Values { get; } = [];
        public void Report(T value) => Values.Add(value);
    }

    private sealed class AllowAllPortalAccess : IPortalAccessService
    {
        public Task<bool> CanAccessAsync(int userId, PortalArea area, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class SelectedPortalAccess(params int[] userIds) : IPortalAccessService
    {
        public Task<bool> CanAccessAsync(int userId, PortalArea area, CancellationToken cancellationToken = default) =>
            Task.FromResult(userIds.Contains(userId));
    }
}
