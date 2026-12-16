using Ibr.Application.Auth;
using Ibr.Application.Mail;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Alerts;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>Prepara una versión inmutable del informe y solo permite enviarla al correo del usuario activo.</summary>
internal sealed class VacationAlertSimulationService(
    VacationAlertReportBuilder reportBuilder,
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IMailService mailService,
    IOptions<VacationAlertsOptions> options,
    IImpersonationWriteGuard writeGuard,
    TimeProvider clock,
    ILogger<VacationAlertSimulationService> logger) : IVacationAlertSimulationService
{
    private readonly Dictionary<Guid, PreparedSimulation> prepared = [];

    public Task<IReadOnlyList<VacationAlertSimulationApproverDto>> GetApproversAsync(
        CancellationToken cancellationToken = default) => reportBuilder.GetApproversAsync(cancellationToken);

    public async Task<VacationAlertSimulationPreviewDto?> PrepareAsync(
        int aprobadorEmployeeId,
        int actorUserId,
        decimal? testRatePercent = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetAuthorizedActorAsync(actorUserId, cancellationToken);
        var allowed = actor is not null
            && VacationAlertTestRecipientPolicy.IsAuthorized(actor.Email, options.Value.DominiosAutorizados, out _);
        var period = VacationAlertCalendar.PeriodoDe(clock.PeruToday());
        var build = testRatePercent is { } explicitRate
            ? await reportBuilder.BuildScenarioAsync(period, aprobadorEmployeeId, explicitRate, cancellationToken)
            : await reportBuilder.BuildAsync(period, aprobadorEmployeeId, cancellationToken);
        var report = build.Aprobadores.FirstOrDefault(item => item.AprobadorEmployeeId == aprobadorEmployeeId);
        if (report is null) return null;

        var original = VacationAlertPdfPayloadCodec.Extract(report.CuerpoHtml);
        var recipient = allowed ? actor!.Email : string.Empty;
        var (subject, body) = VacationAlertEmailBuilder.Build(
            report.AprobadorNombre,
            report.Periodo,
            report.FechaInforme,
            report.FechaLimitePlanificacion,
            report.FechaLimiteRegistroBuk,
            report.Colaboradores,
            report.Bloqueados,
            report.DiasRiesgoTotal,
            report.DiasPlanificados,
            report.DiasRegistrados,
            report.DiasAprobados,
            report.CoberturaRiesgo,
            esPrueba: true,
            testRecipient: recipient,
            portalUrl: options.Value.PortalUrl,
            managementGoal: report.ObjetivoGestion,
            adaptationPeriodActive: report.PeriodoAdaptacionActivo,
            adaptationPeriodEnd: report.FechaFinAdaptacion,
            generatedAt: clock.PeruToday(),
            managedCoverage: report.CoberturaGestionada);

        var previewId = Guid.NewGuid();
        var htmlForPreview = body.Replace("cid:ibr-ekos-logo",
            "data:image/png;base64," + Convert.ToBase64String(original.Logo ?? []), StringComparison.OrdinalIgnoreCase)
            .Replace("cid:ibri-assistant",
                "data:image/png;base64," + Convert.ToBase64String(original.Assistant ?? []), StringComparison.OrdinalIgnoreCase);
        var bloqueos = new List<string>();
        if (!options.Value.PermitirEnvioPrueba)
            bloqueos.Add("El envío de simulación está deshabilitado por configuración.");
        if (!allowed)
            bloqueos.Add("Tu cuenta activa debe tener un correo corporativo de un dominio autorizado.");

        if (allowed && original.Pdf is { Length: > 0 } && original.Logo is { Length: > 0 }
            && original.Assistant is { Length: > 0 })
        {
            prepared[previewId] = new PreparedSimulation(
                actorUserId,
                actor!.Email,
                report.AprobadorEmployeeId,
                subject,
                body,
                original.Pdf,
                original.Logo,
                original.Assistant,
                clock.GetUtcNow().AddMinutes(30));
            ExpireOldEntries();
        }
        else if (original.Pdf is not { Length: > 0 } || original.Logo is not { Length: > 0 }
                 || original.Assistant is not { Length: > 0 })
        {
            bloqueos.Add("No se pudo preparar el PDF o el logotipo del informe.");
        }

        var employeeRows = report.Colaboradores.Select(item =>
        {
            var dto = new VacationAlertSimulationEmployeeDto(
                item.EmployeeId,
                item.FullName,
                string.Empty,
                null,
                item.Risk.Clasificacion,
                VacationAlertRiskClass.Label(item.Risk.Clasificacion),
                item.Risk.DiasRiesgo,
                item.Risk.DiasVencidos,
                item.Risk.DiasAcumulados,
                item.Risk.DiasCriticos,
                item.Risk.DiasAltos,
                item.Risk.DiasPlanificadosValidos,
                item.Risk.DiasRegistradosBuk,
                item.Risk.DiasAprobadosBuk,
                item.Risk.CoberturaUnica,
                item.Risk.DiasPendientes,
                item.Risk.PoliticaVencidos,
                item.Risk.Periodos.Select(periodItem => new VacationAlertSimulationPeriodDto(
                    periodItem.Periodo, periodItem.Bolsa, periodItem.VenceEl, periodItem.Dias,
                    periodItem.Clasificacion, periodItem.ClasificacionLabel)).ToList())
            {
                Seccion = item.Seccion,
                ResponsableDirectoNombre = item.ResponsableDirectoNombre,
                NecesidadTrimestral = item.NecesidadTrimestral is { } quarter
                    ? new VacationAlertQuarterlyDto(quarter.Necesidad, quarter.Vencido, quarter.PorVencer,
                        quarter.Cobertura, quarter.Planificado, quarter.SolicitadoBuk, quarter.Ejecutado, quarter.CarryOperativo,
                        quarter.Inicio, quarter.Fin, quarter.EsProvisional)
                    : null,
                Acciones = item.Acciones.Select(action => new VacationAlertSimulationActionDto(
                    action.Tipo, action.Inicio, action.Fin, action.Dias, action.Estado,
                    action.RequiereConciliacion)
                {
                    PlanIds = action.PlanIds,
                    VacationIds = action.VacationIds
                }).ToList()
            };
            return dto;
        }).ToList();

        return new VacationAlertSimulationPreviewDto(
            report.AprobadorEmployeeId,
            report.AprobadorNombre,
            report.AprobadorEmail,
            report.GerenteNombre,
            report.Periodo,
            report.FechaInforme,
            report.FechaLimitePlanificacion,
            report.FechaLimiteRegistroBuk,
            report.InformeCompleto,
            report.DiasRiesgoTotal,
            report.DiasPlanificados,
            report.DiasRegistrados,
            report.DiasAprobados,
            report.CoberturaRiesgo,
            employeeRows,
            report.Bloqueados.Select(item => new VacationAlertSimulationBlockedDto(item.EmployeeId, item.FullName, item.Motivo)).ToList(),
            report.AprobadorEmail is null ? [] : [report.AprobadorEmail],
            CcOriginal: null,
            BccOriginal: null,
            allowed ? recipient : string.Empty,
            options.Value.DominiosAutorizados.ToArray(),
            bloqueos.Count == 0 ? null : string.Join(" ", bloqueos),
            subject,
            body)
        {
            PreviewId = previewId,
            ObjetivoGestion = report.ObjetivoGestion,
            ObjetivoGestionNoDisponible = report.ObjetivoGestionNoDisponible,
            CuerpoHtmlVistaPrevia = htmlForPreview,
            PdfBase64 = original.Pdf is null ? string.Empty : Convert.ToBase64String(original.Pdf)
        };
    }

    public async Task<VacationAlertSimulationSendResult> SendTestAsync(
        VacationAlertSimulationSendRequest request,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (!options.Value.PermitirEnvioPrueba)
            return new(false, "El envío de simulación está deshabilitado por configuración.", null, null);
        if (request.ActorUserId is not { } actorUserId || !prepared.TryGetValue(request.PreviewId, out var snapshot)
            || snapshot.ActorUserId != actorUserId)
            return new(false, "La previsualización expiró o no pertenece a tu sesión. Genera el informe otra vez.", null, null);
        if (snapshot.ExpiresAt < clock.GetUtcNow())
        {
            prepared.Remove(request.PreviewId);
            return new(false, "La previsualización expiró. Genera el informe otra vez.", null, null);
        }

        var actor = await GetAuthorizedActorAsync(actorUserId, cancellationToken);
        if (actor is null || !string.Equals(actor.Email, snapshot.Recipient, StringComparison.OrdinalIgnoreCase))
            return new(false, "Tu correo corporativo cambió o la cuenta está inactiva. Genera el informe otra vez.", snapshot.Subject, snapshot.Recipient);
        if (!VacationAlertTestRecipientPolicy.IsAuthorized(snapshot.Recipient, options.Value.DominiosAutorizados, out var domainError))
            return new(false, domainError, snapshot.Subject, snapshot.Recipient);

        try
        {
            await mailService.SendAsync(new MailRequest(
                [snapshot.Recipient],
                snapshot.Subject,
                snapshot.Html,
                IsHtml: true,
                Cc: null,
                Bcc: null,
                Attachments:
                [
                    new MailAttachment("informe-gestion-vacacional.pdf", "application/pdf", snapshot.Pdf),
                    new MailAttachment("ibr-ekos-logo.png", "image/png", snapshot.Logo, "ibr-ekos-logo", IsInline: true),
                    new MailAttachment("ibri-guiding.png", "image/png", snapshot.Assistant, "ibri-assistant", IsInline: true)
                ]), cancellationToken);
            prepared.Remove(request.PreviewId);
            logger.LogInformation(
                "Simulación vacacional enviada. ActorUserId={ActorUserId}; AprobadorEmployeeId={ApproverEmployeeId}; destinatario propio; AlertasOficialesCreadas=0.",
                actorUserId, snapshot.ApproverEmployeeId);
            return new(true, null, snapshot.Subject, snapshot.Recipient);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception,
                "Falló el envío de simulación. ActorUserId={ActorUserId}; AprobadorEmployeeId={ApproverEmployeeId}.",
                actorUserId, snapshot.ApproverEmployeeId);
            return new(false, "No se pudo enviar la simulación. " + exception.Message, snapshot.Subject, snapshot.Recipient);
        }
    }

    private async Task<AuthorizedActor?> GetAuthorizedActorAsync(int userId, CancellationToken cancellationToken)
    {
        if (userId <= 0) return null;
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var actor = await db.AppUsers.AsNoTracking()
            .Where(user => user.UserId == userId && user.IsActive == true && user.EmployeeId != null)
            .Select(user => new { user.UserId, user.EmployeeId, user.EmailCorporativo })
            .SingleOrDefaultAsync(cancellationToken);
        if (actor is null || string.IsNullOrWhiteSpace(actor.EmailCorporativo)) return null;
        var recipient = VacationAlertTestRecipientPolicy.Normalize(actor.EmailCorporativo);
        return recipient is null ? null : new AuthorizedActor(actor.UserId, actor.EmployeeId!.Value, recipient);
    }

    private void ExpireOldEntries()
    {
        var now = clock.GetUtcNow();
        foreach (var key in prepared.Where(pair => pair.Value.ExpiresAt < now).Select(pair => pair.Key).ToArray())
            prepared.Remove(key);
    }

    private sealed record AuthorizedActor(int UserId, int EmployeeId, string Email);
    private sealed record PreparedSimulation(int ActorUserId, string Recipient, int ApproverEmployeeId,
        string Subject, string Html, byte[] Pdf, byte[] Logo, byte[] Assistant, DateTimeOffset ExpiresAt);
}
