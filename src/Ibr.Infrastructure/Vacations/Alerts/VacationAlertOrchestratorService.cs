using Ibr.Application.Auth;
using Ibr.Application.Mail;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Alerts;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>
/// Orquestador de alertas del Portal de Remuneraciones. Reutiliza el motor de riesgo de la
/// Fase 1, las alertas oficiales ya congeladas y el outbox existente; no crea otro motor,
/// otro outbox ni modifica la necesidad originalmente comunicada.
/// </summary>
internal sealed class VacationAlertOrchestratorService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    IPlanningLedgerReader ledgerReader,
    IExpiredDaysPolicyService policyService,
    IMailService mailService,
    IOptions<VacationAlertsOptions> options,
    IImpersonationWriteGuard writeGuard,
    ILogger<VacationAlertOrchestratorService> logger) : IVacationAlertOrchestratorService
{

    public async Task<VacationAlertFollowUpPageDto> GetFollowUpAsync(
        VacationAlertFollowUpQuery query,
        CancellationToken cancellationToken = default)
    {
        var today = clock.PeruToday();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var periods = await LoadRiskPeriodsAsync(db, cancellationToken);
        var selected = query.Periodo is { } requested && periods.Contains(requested)
            ? requested
            : periods.FirstOrDefault();

        if (periods.Count == 0)
        {
            return EmptyFollowUp([]);
        }

        var alerts = await LoadRiskAlertsAsync(db, selected, cancellationToken);
        var progress = await LoadProgressAsync(
            db,
            alerts.SelectMany(alert => alert.Detalles).Select(detail => detail.EmployeeId).Distinct().ToArray(),
            today,
            cancellationToken);

        var approvers = new List<VacationAlertApproverFollowUpDto>();
        var globalObservations = new List<VacationAlertObservationDto>();

        foreach (var alert in alerts)
        {
            var employees = new List<VacationAlertEmployeeFollowUpDto>();
            var approverObservations = new List<VacationAlertObservationDto>();

            if (alert.Aprobador.Status != "activo")
            {
                approverObservations.Add(new VacationAlertObservationDto(
                    "aprobador_inactivo",
                    "El aprobador ya no está activo. Revisa la reasignación del caso.",
                    "warning"));
            }

            foreach (var detail in alert.Detalles)
            {
                var current = progress.GetValueOrDefault(detail.EmployeeId);
                var frozenNeed = Math.Max(0m, detail.DiasRiesgo);
                var blocked = current is null || current.Risk.LedgerBloqueado;
                var planned = blocked ? 0m : Math.Min(current!.Risk.DiasPlanificadosValidos, frozenNeed);
                var registered = blocked ? 0m : Math.Min(current!.Risk.DiasRegistradosBuk, frozenNeed);
                var approved = blocked ? 0m : Math.Min(current!.Risk.DiasAprobadosBuk, frozenNeed);
                var coverage = blocked ? 0m : Math.Min(current!.Risk.CoberturaUnica, frozenNeed);
                var pending = blocked ? frozenNeed : Math.Max(0m, frozenNeed - coverage);
                var observations = BuildEmployeeObservations(detail, frozenNeed, current);

                employees.Add(new VacationAlertEmployeeFollowUpDto(
                    detail.EmployeeId,
                    detail.Employee.FullName,
                    detail.Employee.Email,
                    detail.BossActual?.FullName,
                    detail.Clasificacion ?? VacationAlertRiskClass.Regularizacion,
                    ClassificationLabel(detail.Clasificacion),
                    frozenNeed,
                    planned,
                    registered,
                    approved,
                    coverage,
                    pending,
                    Share(coverage, frozenNeed),
                    blocked,
                    current?.Risk.PoliticaVencidos ?? (policyService.GetForMonth(today) == ExpiredDaysPolicy.Carry ? "Carry" : "Freeze"),
                    observations,
                    blocked
                        ? []
                        : current!.Risk.Periodos.Select(period => new VacationAlertPeriodFollowUpDto(
                            period.Periodo,
                            period.Bolsa,
                            period.VenceEl,
                            period.Dias,
                            period.Clasificacion,
                            period.ClasificacionLabel)).ToList()));
            }

            var needTotal = employees.Sum(employee => employee.Necesidad);
            var coverageTotal = employees.Sum(employee => employee.Cobertura);
            var approverComplete = employees.All(employee => !employee.Bloqueado);

            approvers.Add(new VacationAlertApproverFollowUpDto(
                alert.AprobadorEmployeeId,
                alert.Aprobador.FullName,
                alert.AprobadorEmail,
                alert.GerenteEmployeeId,
                alert.Gerente?.FullName,
                needTotal,
                employees.Sum(employee => employee.Planificado),
                employees.Sum(employee => employee.Registrado),
                employees.Sum(employee => employee.Aprobado),
                coverageTotal,
                employees.Sum(employee => employee.Pendiente),
                Share(coverageTotal, needTotal),
                employees.Count,
                approverComplete,
                employees,
                approverObservations.Concat(employees.SelectMany(employee => employee.Observaciones)).ToList()));
        }

        if (approvers.Any(approver => !approver.InformeCompleto))
        {
            globalObservations.Add(new VacationAlertObservationDto(
                "ledger_bloqueado",
                "Hay colaboradores con ledger bloqueado. Su avance no se presenta como definitivo; los demás aprobadores se muestran completos.",
                "warning"));
        }

        var totalNeed = approvers.Sum(approver => approver.Necesidad);
        var totalCoverage = approvers.Sum(approver => approver.Cobertura);
        var totalRegistered = approvers.Sum(approver => approver.Registrado);
        var totalApproved = approvers.Sum(approver => approver.Aprobado);
        var totalPending = approvers.Sum(approver => approver.Pendiente);

        return new VacationAlertFollowUpPageDto(
            selected,
            periods.Select(PeriodOption).ToList(),
            BuildMilestones(selected, totalNeed, totalCoverage, totalRegistered, today),
            totalNeed,
            approvers.Sum(approver => approver.Planificado),
            totalRegistered,
            totalApproved,
            totalCoverage,
            totalPending,
            Share(totalCoverage, totalNeed),
            Share(totalRegistered, totalNeed),
            Share(totalApproved, totalNeed),
            approvers.Count,
            approvers.Sum(approver => approver.Colaboradores),
            CountByClass(approvers, VacationAlertRiskClass.Critico),
            CountByClass(approvers, VacationAlertRiskClass.Alto),
            CountByClass(approvers, VacationAlertRiskClass.Regularizacion),
            approvers.All(approver => approver.InformeCompleto),
            approvers.OrderBy(approver => approver.AprobadorNombre, StringComparer.CurrentCultureIgnoreCase).ToList(),
            globalObservations);
    }

    public async Task<VacationAlertNotificationsPageDto> GetNotificationsAsync(
        VacationAlertNotificationsQuery query,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var periods = (await db.VacationAlertNotifications
                .AsNoTracking()
                .Select(notification => notification.Alert.Periodo)
                .Distinct()
                .ToListAsync(cancellationToken))
            .OrderByDescending(period => period)
            .ToList();
        if (periods.Count == 0)
        {
            return new VacationAlertNotificationsPageDto(null, [], [], []);
        }

        var selected = query.Periodo is { } requested && periods.Contains(requested)
            ? requested
            : periods[0];

        var notificationsQuery = db.VacationAlertNotifications
            .AsNoTracking()
            .Include(notification => notification.Alert)
                .ThenInclude(alert => alert.Aprobador)
            .Where(notification => notification.Alert.Periodo == selected);

        if (!string.IsNullOrWhiteSpace(query.TipoEvento))
            notificationsQuery = notificationsQuery.Where(notification => notification.TipoEvento == query.TipoEvento);
        if (!string.IsNullOrWhiteSpace(query.Estado))
            notificationsQuery = notificationsQuery.Where(notification => notification.Estado == query.Estado);

        var notifications = await notificationsQuery
            .OrderByDescending(notification => notification.CreatedAt)
            .ThenByDescending(notification => notification.NotificacionId)
            .ToListAsync(cancellationToken);

        var approvers = await db.VacationAlerts
            .AsNoTracking()
            .Where(alert => alert.Periodo == selected && alert.Tipo == VacationAlertType.Riesgo)
            .Select(alert => new
            {
                alert.AlertId,
                alert.AprobadorEmployeeId,
                alert.Aprobador.FullName,
                alert.AprobadorEmail
            })
            .Distinct()
            .ToListAsync(cancellationToken);

        return new VacationAlertNotificationsPageDto(
            selected,
            periods.Select(PeriodOption).ToList(),
            approvers
                .OrderBy(approver => approver.FullName, StringComparer.CurrentCultureIgnoreCase)
                .Select(approver => new VacationAlertApproverOptionDto(
                    approver.AlertId,
                    approver.AprobadorEmployeeId,
                    approver.FullName,
                    approver.AprobadorEmail))
                .ToList(),
            notifications.Select(notification => new VacationAlertNotificationHistoryDto(
                notification.NotificacionId,
                notification.AlertId,
                notification.Alert.Periodo,
                notification.Alert.AprobadorEmployeeId,
                notification.Alert.Aprobador.FullName,
                notification.Alert.AprobadorEmail,
                notification.TipoEvento,
                notification.Destinatario,
                notification.CC,
                notification.Asunto,
                notification.CuerpoHtml,
                notification.Estado,
                notification.ProgramadaEl,
                notification.EnviadaEl,
                notification.Intentos,
                notification.Error,
                notification.ProximoIntentoEl)).ToList());
    }

    public async Task<VacationAlertReminderPreviewDto?> PrepareReminderAsync(
        int alertId,
        CancellationToken cancellationToken = default)
    {
        var built = await BuildReminderAsync(alertId, esPrueba: false, testRecipient: null, cancellationToken);
        return built?.Preview;
    }

    public async Task<VacationAlertReminderPreviewDto?> QueueReminderAsync(
        int alertId,
        int? actorUserId,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        var built = await BuildReminderAsync(alertId, esPrueba: false, testRecipient: null, cancellationToken);
        if (built is null) return null;
        if (built.Preview.YaExiste) return built.Preview;

        var now = clock.UtcStamp();
        var notification = new VacationAlertNotification
        {
            AlertId = alertId,
            TipoEvento = VacationAlertNotificationEvent.Recordatorio,
            Destinatario = built.Preview.Destinatario!,
            Asunto = built.Preview.Asunto,
            CuerpoHtml = built.Preview.CuerpoHtml,
            Estado = VacationAlertNotificationState.Pendiente,
            ProgramadaEl = now,
            Intentos = 0,
            ClaveIdempotencia = built.Preview.ClaveIdempotencia,
            CreatedAt = now
        };

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.VacationAlertNotifications.Add(notification);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            var existing = await db.VacationAlertNotifications
                .AsNoTracking()
                .FirstOrDefaultAsync(item => item.ClaveIdempotencia == built.Preview.ClaveIdempotencia, cancellationToken);
            if (existing is not null)
            {
                return built.Preview with { YaExiste = true, NotificacionId = existing.NotificacionId };
            }

            throw;
        }

        logger.LogInformation(
            "Recordatorio manual de alerta preparado. ActorUserId={ActorUserId}; AlertId={AlertId}; AprobadorEmployeeId={AprobadorEmployeeId}; " +
            "Destinatario={Destinatario}; ClaveIdempotencia={Clave}; EnvioAutomatico=false.",
            actorUserId,
            alertId,
            built.Preview.AprobadorEmployeeId,
            built.Preview.Destinatario,
            built.Preview.ClaveIdempotencia);

        return built.Preview with { YaExiste = false, NotificacionId = notification.NotificacionId };
    }

    public async Task<VacationAlertNotificationTestResult> SendNotificationTestAsync(
        int notificationId,
        string testRecipient,
        int? actorUserId,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        if (!options.Value.PermitirEnvioPrueba)
        {
            return new(false, "El envío de prueba está deshabilitado (VacationAlerts:PermitirEnvioPrueba=false).", null, null);
        }

        var recipient = VacationAlertTestRecipientPolicy.Normalize(testRecipient);
        if (recipient is null)
            return new(false, "Indica un destinatario de prueba válido.", null, null);
        if (!VacationAlertTestRecipientPolicy.IsAuthorized(recipient, options.Value.DominiosAutorizados, out var domainError))
            return new(false, domainError, null, recipient);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var notification = await db.VacationAlertNotifications
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.NotificacionId == notificationId, cancellationToken);
        if (notification is null)
            return new(false, "La notificación ya no existe.", null, recipient);

        var subject = VacationAlertTestRecipientPolicy.MarkAsTest(notification.Asunto);
        var body = VacationAlertEmailBuilder.AddTestBanner(notification.CuerpoHtml, recipient);

        return await SendTestAsync(notification.AlertId, subject, body, recipient, actorUserId, cancellationToken);
    }

    public async Task<VacationAlertNotificationTestResult> SendReminderTestAsync(
        int alertId,
        string testRecipient,
        int? actorUserId,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        if (!options.Value.PermitirEnvioPrueba)
        {
            return new(false, "El envío de prueba está deshabilitado (VacationAlerts:PermitirEnvioPrueba=false).", null, null);
        }

        var recipient = VacationAlertTestRecipientPolicy.Normalize(testRecipient);
        if (recipient is null)
            return new(false, "Indica un destinatario de prueba válido.", null, null);
        if (!VacationAlertTestRecipientPolicy.IsAuthorized(recipient, options.Value.DominiosAutorizados, out var domainError))
            return new(false, domainError, null, recipient);

        var built = await BuildReminderAsync(alertId, esPrueba: true, testRecipient: recipient, cancellationToken);
        if (built is null)
            return new(false, "La alerta ya no existe.", null, recipient);

        return await SendTestAsync(alertId, built.Preview.Asunto, built.Preview.CuerpoHtml, recipient, actorUserId, cancellationToken);
    }

    public async Task<VacationAlertConfigurationDto> GetConfigurationAsync(
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var endpoints = await db.IntegrationEndpoints
            .AsNoTracking()
            .Where(endpoint => endpoint.Code == "vacation-alerts-generate" || endpoint.Code == "vacation-alerts-send")
            .OrderBy(endpoint => endpoint.Code)
            .Select(endpoint => new VacationAlertEndpointStateDto(
                endpoint.Code,
                endpoint.DisplayName ?? endpoint.Code,
                endpoint.CronExpression,
                endpoint.TimeZoneId,
                endpoint.IsEnabled,
                endpoint.AutoRunEnabled,
                endpoint.AllowManualRun,
                endpoint.RecoveryPolicy,
                endpoint.LastFiredAt))
            .ToListAsync(cancellationToken);

        return new VacationAlertConfigurationDto(
            [
                new("informe", "Informe inicial", 15, 15, "Emisión del informe de riesgo crítico, alto y regularización."),
                new("planificacion", "Límite de planificación", 25, 23, "Fecha límite para registrar planes locales en el período."),
                new("registro", "Límite de registro en Buk", 30, 28, "Fecha límite para registrar la solicitud en Buk.")
            ],
            VacationAlertCalendar.TimeZoneId,
            options.Value.EnvioHabilitado,
            options.Value.PermitirEnvioPrueba,
            options.Value.MaxIntentos,
            options.Value.MaxAgeDias,
            options.Value.MaxPorCorrida,
            options.Value.DominiosAutorizados.ToArray(),
            endpoints);
    }

    private async Task<ReminderBuild?> BuildReminderAsync(
        int alertId,
        bool esPrueba,
        string? testRecipient,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var alert = await db.VacationAlerts
            .AsNoTracking()
            .Include(item => item.Aprobador)
            .Include(item => item.Gerente)
            .Include(item => item.Detalles)
                .ThenInclude(detail => detail.Employee)
            .Include(item => item.Detalles)
                .ThenInclude(detail => detail.BossActual)
            .AsSplitQuery()
            .FirstOrDefaultAsync(item => item.AlertId == alertId && item.Tipo == VacationAlertType.Riesgo, cancellationToken);
        if (alert is null || string.IsNullOrWhiteSpace(alert.AprobadorEmail)) return null;

        var today = clock.PeruToday();
        var progress = await LoadProgressAsync(
            db,
            alert.Detalles.Select(detail => detail.EmployeeId).Distinct().ToArray(),
            today,
            cancellationToken);

        var collaborators = new List<VacationAlertEmployeeReport>();
        var blocked = new List<VacationAlertBlockedReport>();
        foreach (var detail in alert.Detalles)
        {
            var current = progress.GetValueOrDefault(detail.EmployeeId);
            var risk = current?.Risk ?? VacationAlertEmployeeRisk.Bloqueado(
                policyService.GetForMonth(today) == ExpiredDaysPolicy.Carry ? "Carry" : "Freeze");
            collaborators.Add(new VacationAlertEmployeeReport(
                detail.EmployeeId,
                detail.Employee.FullName,
                detail.Employee.Email,
                detail.BossEmployeeIdActual,
                detail.BossActual?.FullName,
                risk));
            if (risk.LedgerBloqueado)
            {
                blocked.Add(new VacationAlertBlockedReport(
                    detail.EmployeeId,
                    detail.Employee.FullName,
                    "Ledger bloqueado: el avance del colaborador no es definitivo."));
            }
        }

        var period = alert.Periodo;
        var reportDate = VacationAlertCalendar.FechaInforme(period);
        var planningDeadline = alert.FechaVencePlan ?? VacationAlertCalendar.FechaLimitePlanificacion(period);
        var registryDeadline = alert.FechaVenceEjecucion ?? VacationAlertCalendar.FechaLimiteRegistroBuk(period);
        var (subject, body) = VacationAlertEmailBuilder.Build(
            alert.Aprobador.FullName,
            period,
            reportDate,
            planningDeadline,
            registryDeadline,
            collaborators,
            blocked,
            collaborators.Sum(item => item.Risk.DiasRiesgo),
            collaborators.Sum(item => item.Risk.DiasPlanificadosValidos),
            collaborators.Sum(item => item.Risk.DiasRegistradosBuk),
            collaborators.Sum(item => item.Risk.DiasAprobadosBuk),
            collaborators.Sum(item => item.Risk.CoberturaUnica),
            esPrueba,
            testRecipient,
            esRecordatorio: true,
            notaAdicional: $"Necesidad original comunicada: {Days(alert.DiasRiesgoTotal)} d. El avance mostrado es el operativo actual.");

        var key = BuildReminderKey(period, alert.AprobadorEmployeeId, today);
        var existing = await db.VacationAlertNotifications
            .AsNoTracking()
            .FirstOrDefaultAsync(notification => notification.ClaveIdempotencia == key, cancellationToken);

        var preview = new VacationAlertReminderPreviewDto(
            alertId,
            alert.AprobadorEmployeeId,
            alert.Aprobador.FullName,
            alert.AprobadorEmail,
            subject,
            body,
            key,
            existing is not null,
            existing?.NotificacionId);

        return new ReminderBuild(alert, preview);
    }

    private async Task<VacationAlertNotificationTestResult> SendTestAsync(
        int alertId,
        string subject,
        string body,
        string recipient,
        int? actorUserId,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = VacationAlertPdfPayloadCodec.Extract(body);
            var attachments = new List<MailAttachment>();
            if (payload.Pdf is { Length: > 0 } pdf)
                attachments.Add(new MailAttachment("informe-gestion-vacacional.pdf", "application/pdf", pdf));
            if (payload.Logo is { Length: > 0 } logo)
                attachments.Add(new MailAttachment("ibr-ekos-logo.png", "image/png", logo, "ibr-ekos-logo", IsInline: true));
            if (payload.Assistant is { Length: > 0 } assistant)
                attachments.Add(new MailAttachment("ibri-guiding.png", "image/png", assistant, "ibri-assistant", IsInline: true));
            await mailService.SendAsync(
                new MailRequest([recipient], subject, payload.Html, IsHtml: true, Cc: null, Bcc: null,
                    Attachments: attachments.Count == 0 ? null : attachments),
                cancellationToken);

            logger.LogInformation(
                "Prueba de notificación de alerta enviada. ActorUserId={ActorUserId}; AlertId={AlertId}; DestinatarioPrueba={Destinatario}; " +
                "Asunto={Asunto}; CorreoOficialCreado=0; EnvioAutomatico=false.",
                actorUserId,
                alertId,
                recipient,
                subject);

            return new(true, null, subject, recipient);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(
                exception,
                "Falló la prueba de notificación de alerta. ActorUserId={ActorUserId}; AlertId={AlertId}; DestinatarioPrueba={Destinatario}.",
                actorUserId,
                alertId,
                recipient);

            return new(false, "No se pudo enviar el correo de prueba: " + exception.Message, subject, recipient);
        }
    }

    private async Task<CurrentProgressMap> LoadProgressAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        if (employeeIds.Count == 0) return new CurrentProgressMap(new Dictionary<int, CurrentProgress>());

        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        var ledger = await ledgerReader.LoadAsync(db, ids, today, cancellationToken);
        var plans = await db.VacationPlans
            .AsNoTracking()
            .Where(plan => ids.Contains(plan.EmployeeId)
                           && plan.DeletedAt == null
                           && plan.FechaFinPropuesta >= today)
            .ToListAsync(cancellationToken);
        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => ids.Contains(request.EmployeeId)
                              && request.VacationId > 0
                              && request.EndDate >= today
                              && (request.RequiereAuditoria == null || request.RequiereAuditoria == false))
            .ToListAsync(cancellationToken);

        var plansByEmployee = plans
            .GroupBy(plan => plan.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationPlan>)group.ToList());
        var requestsByEmployee = requests
            .GroupBy(request => request.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationRequest>)group.ToList());
        var ledgerByEmployee = ledger.Rows
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationLedgerFinal>)group.ToList());
        var policy = policyService.GetForMonth(today);

        var result = new Dictionary<int, CurrentProgress>();
        foreach (var employeeId in ids)
        {
            var risk = VacationAlertRiskCalculator.Calculate(
                employeeId,
                ledgerByEmployee.GetValueOrDefault(employeeId) ?? [],
                plansByEmployee.GetValueOrDefault(employeeId) ?? [],
                requestsByEmployee.GetValueOrDefault(employeeId) ?? [],
                today,
                policy,
                ledger.BlockedEmployees.Contains(employeeId));
            result[employeeId] = new CurrentProgress(risk);
        }

        return new CurrentProgressMap(result);
    }

    private async Task<List<DateOnly>> LoadRiskPeriodsAsync(IbrDbContext db, CancellationToken cancellationToken) =>
        (await db.VacationAlerts
            .AsNoTracking()
            .Where(alert => alert.Tipo == VacationAlertType.Riesgo)
            .Select(alert => alert.Periodo)
            .Distinct()
            .ToListAsync(cancellationToken))
        .OrderByDescending(period => period)
        .ToList();

    private static async Task<List<VacationAlert>> LoadRiskAlertsAsync(
        IbrDbContext db,
        DateOnly period,
        CancellationToken cancellationToken) =>
        await db.VacationAlerts
            .AsNoTracking()
            .Include(alert => alert.Aprobador)
            .Include(alert => alert.Gerente)
            .Include(alert => alert.Detalles)
                .ThenInclude(detail => detail.Employee)
            .Include(alert => alert.Detalles)
                .ThenInclude(detail => detail.BossActual)
            .AsSplitQuery()
            .Where(alert => alert.Periodo == period && alert.Tipo == VacationAlertType.Riesgo)
            .OrderBy(alert => alert.Aprobador.FullName)
            .ToListAsync(cancellationToken);

    private static List<VacationAlertObservationDto> BuildEmployeeObservations(
        VacationAlertDetail detail,
        decimal frozenNeed,
        CurrentProgress? current)
    {
        var observations = new List<VacationAlertObservationDto>();
        if (current is null || current.Risk.LedgerBloqueado)
        {
            observations.Add(new VacationAlertObservationDto(
                "ledger_bloqueado",
                "Ledger bloqueado: el avance del colaborador no se presenta como definitivo.",
                "warning",
                detail.EmployeeId,
                detail.Employee.FullName));
            return observations;
        }

        if (Math.Abs(current.Risk.DiasRiesgo - frozenNeed) > 0.0001m)
        {
            observations.Add(new VacationAlertObservationDto(
                "necesidad_actual",
                $"Necesidad actual {Days(current.Risk.DiasRiesgo)} d; necesidad comunicada {Days(frozenNeed)} d. Se mantiene la necesidad original.",
                "warning",
                detail.EmployeeId,
                detail.Employee.FullName));
        }

        if (current.Risk.DiasRiesgo <= 0m && frozenNeed > 0m)
        {
            observations.Add(new VacationAlertObservationDto(
                "riesgo_actual_cero",
                "El ledger actual ya no muestra riesgo para este colaborador; se conserva la necesidad comunicada.",
                "info",
                detail.EmployeeId,
                detail.Employee.FullName));
        }

        if (!string.Equals(detail.Employee.Status, "activo", StringComparison.OrdinalIgnoreCase))
        {
            observations.Add(new VacationAlertObservationDto(
                "colaborador_inactivo",
                "El colaborador ya no está activo. Revisa el caso antes de planificar.",
                "warning",
                detail.EmployeeId,
                detail.Employee.FullName));
        }

        var currentBossId = detail.Employee.BossIdMap ?? detail.Employee.BossId;
        if (detail.BossEmployeeIdActual is { } frozenBossId && currentBossId != frozenBossId)
        {
            observations.Add(new VacationAlertObservationDto(
                "jefe_cambio",
                "El jefe actual del colaborador cambió respecto al informe original.",
                "info",
                detail.EmployeeId,
                detail.Employee.FullName));
        }

        if (frozenNeed > 0m && current.Risk.CoberturaUnica <= 0m)
        {
            observations.Add(new VacationAlertObservationDto(
                "sin_cobertura",
                "Sin planificación ni registro que cubra la necesidad comunicada.",
                "warning",
                detail.EmployeeId,
                detail.Employee.FullName));
        }

        return observations;
    }

    private static List<VacationAlertMilestoneDto> BuildMilestones(
        DateOnly period,
        decimal need,
        decimal coverage,
        decimal registered,
        DateOnly today)
    {
        var report = VacationAlertCalendar.FechaInforme(period);
        var planning = VacationAlertCalendar.FechaLimitePlanificacion(period);
        var registry = VacationAlertCalendar.FechaLimiteRegistroBuk(period);
        return
        [
            Milestone("informe", "Informe inicial", report, today, 0m),
            Milestone("planificacion", "Límite de planificación", planning, today, Math.Max(0m, need - coverage)),
            Milestone("registro", "Límite de registro en Buk", registry, today, Math.Max(0m, need - registered))
        ];
    }

    private static VacationAlertMilestoneDto Milestone(
        string code,
        string label,
        DateOnly date,
        DateOnly today,
        decimal pending)
    {
        var state = today < date
            ? "pendiente"
            : today == date
                ? "hoy"
                : pending > 0m ? "vencido" : "completado";
        var stateLabel = state switch
        {
            "completado" => "Completado",
            "vencido" => "Vencido con pendiente",
            "hoy" => "Hoy",
            _ => "Pendiente"
        };
        return new VacationAlertMilestoneDto(code, label, date, state, stateLabel);
    }

    private static VacationAlertPeriodOptionDto PeriodOption(DateOnly period) =>
        new(period.Year, period.Month, MonthLabel(period));

    private static VacationAlertFollowUpPageDto EmptyFollowUp(IReadOnlyList<VacationAlertPeriodOptionDto> periods) =>
        new(null, periods, [], 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0, 0, 0, 0, true, [], []);

    private static int CountByClass(IReadOnlyList<VacationAlertApproverFollowUpDto> approvers, string classification) =>
        approvers.Sum(approver => approver.ColaboradoresDetalle.Count(employee => employee.Clasificacion == classification));

    /// <summary>Etiqueta tolerante con alertas históricas que solo distinguían «Riesgo»/«Devengo».</summary>
    private static string ClassificationLabel(string? value) => value switch
    {
        "Riesgo" => "Riesgo",
        "Devengo" => "Devengo",
        _ => VacationAlertRiskClass.Label(value)
    };

    private static decimal Share(decimal part, decimal total) =>
        total <= 0m ? 0m : decimal.Round(part / total * 100m, 2);

    private static string BuildReminderKey(DateOnly period, int approverEmployeeId, DateOnly today) =>
        $"vacaciones-alerta:{period:yyyyMMdd}:recordatorio:{approverEmployeeId}:{today:yyyyMMdd}";

    private static string Days(decimal value) => value.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("es-PE"));

    private static string MonthLabel(DateOnly period)
    {
        var culture = System.Globalization.CultureInfo.GetCultureInfo("es-PE");
        var month = period.ToString("MMMM yyyy", culture);
        return string.IsNullOrWhiteSpace(month)
            ? period.ToString("MM/yyyy", culture)
            : char.ToUpper(month[0], culture) + month[1..];
    }

    private sealed record CurrentProgress(VacationAlertEmployeeRisk Risk);

    private sealed record CurrentProgressMap(IReadOnlyDictionary<int, CurrentProgress> Items)
    {
        public CurrentProgress? GetValueOrDefault(int employeeId) => Items.GetValueOrDefault(employeeId);
    }

    private sealed record ReminderBuild(VacationAlert Alert, VacationAlertReminderPreviewDto Preview);
}
