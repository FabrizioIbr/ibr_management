using Ibr.Application.Auth;
using Ibr.Application.Mail;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Alerts;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>
/// Despachador del outbox de alertas. Cada fila se reclama de forma atómica (Pendiente → Enviando)
/// para que dos instancias no envíen el mismo correo. Una fila Enviando vencida requiere revisión:
/// no se reclama de nuevo porque el resultado del proveedor podría ser ambiguo.
/// </summary>
internal sealed class VacationAlertNotificationDispatcher(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IMailService mailService,
    IOptions<VacationAlertsOptions> options,
    TimeProvider clock,
    IImpersonationWriteGuard? writeGuard = null) : IVacationAlertNotificationDispatcher
{
    private static readonly string[] ActiveAlertStates =
    [
        VacationAlertState.Abierta,
        VacationAlertState.EnPlazo,
        VacationAlertState.Recordatorio,
        VacationAlertState.Prorroga,
        VacationAlertState.Escalada
    ];

    public async Task<VacationAlertDispatchResult> DispatchAsync(
        VacationAlertDispatchRequest request,
        CancellationToken cancellationToken = default)
    {
        // En segundo plano el guard no tiene usuario y permite; bajo suplantación deniega (solo lectura).
        if (!request.DryRun && writeGuard is not null)
        {
            await writeGuard.EnsureCanWriteAsync(cancellationToken);
        }

        var now = clock.UtcStamp();
        var minScheduled = now.AddDays(-Math.Max(0, options.Value.MaxAgeDias));
        var take = Math.Clamp(request.MaxNotifications <= 0 ? options.Value.MaxPorCorrida : request.MaxNotifications, 1, 500);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.VacationAlertNotifications
            .AsNoTracking()
            .Where(notification =>
                notification.Estado == VacationAlertNotificationState.Pendiente
                && notification.ProgramadaEl <= now
                && notification.ProgramadaEl >= minScheduled
                && (notification.ProximoIntentoEl == null || notification.ProximoIntentoEl <= now)
                && (request.NotificationIds == null || request.NotificationIds.Contains(notification.NotificacionId))
                && ActiveAlertStates.Contains(notification.Alert.Estado))
            .OrderBy(notification => notification.ProgramadaEl)
            .Take(take)
            .Select(notification => new VacationAlertDispatchCandidate(
                notification.NotificacionId,
                notification.AlertId,
                notification.TipoEvento,
                notification.Destinatario,
                notification.Asunto,
                notification.ProgramadaEl,
                notification.Alert.Aprobador.FullName,
                notification.Alert.Tipo,
                notification.Alert.Periodo))
            .ToListAsync(cancellationToken);

        if (request.DryRun)
        {
            return new VacationAlertDispatchResult(
                DryRun: true,
                Eligible: rows.Count,
                Claimed: 0,
                Sent: 0,
                Failed: 0,
                Skipped: 0,
                rows,
                Notes: null);
        }

        if (!options.Value.EnvioHabilitado)
        {
            return new VacationAlertDispatchResult(
                DryRun: false,
                Eligible: rows.Count,
                Claimed: 0,
                Sent: 0,
                Failed: 0,
                Skipped: rows.Count,
                Candidates: [],
                Notes: "El envío de advertencias vacacionales está deshabilitado (VacationAlerts:EnvioHabilitado=false). " +
                       "No se envió ningún correo.");
        }

        var claimed = 0;
        var sent = 0;
        var failed = 0;
        var skipped = 0;

        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Claim atómico: solo una instancia puede pasar de Pendiente a Enviando. Una fila
            // Enviando vencida se conserva para revisión y nunca se reenvía automáticamente.
            var claimedRows = await db.VacationAlertNotifications
                .Where(notification => notification.NotificacionId == row.NotificationId
                                       && notification.Estado == VacationAlertNotificationState.Pendiente)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(notification => notification.Estado, VacationAlertNotificationState.Enviando)
                    .SetProperty(notification => notification.ProximoIntentoEl, now.AddMinutes(15)),
                    cancellationToken);
            if (claimedRows == 0)
            {
                skipped++;
                continue;
            }

            claimed++;
            try
            {
                var message = await db.VacationAlertNotifications
                    .AsNoTracking()
                    .Where(notification => notification.NotificacionId == row.NotificationId)
                    .Select(notification => new
                    {
                        notification.Asunto,
                        notification.CuerpoHtml,
                        notification.CC,
                        notification.Intentos
                    })
                    .SingleAsync(cancellationToken);

                var payload = VacationAlertPdfPayloadCodec.Extract(message.CuerpoHtml);
                var attachments = new List<MailAttachment>();
                if (payload.Pdf is { Length: > 0 } pdf)
                    attachments.Add(new MailAttachment("informe-gestion-vacacional.pdf", "application/pdf", pdf));
                if (payload.Logo is { Length: > 0 } logo)
                    attachments.Add(new MailAttachment("ibr-ekos-logo.png", "image/png", logo, "ibr-ekos-logo", IsInline: true));
                if (payload.Assistant is { Length: > 0 } assistant)
                    attachments.Add(new MailAttachment("ibri-guiding.png", "image/png", assistant, "ibri-assistant", IsInline: true));

                await mailService.SendAsync(
                    new MailRequest([row.Destinatario], message.Asunto, payload.Html, IsHtml: true,
                        Attachments: attachments.Count == 0 ? null : attachments),
                    cancellationToken);

                await db.VacationAlertNotifications
                    .Where(notification => notification.NotificacionId == row.NotificationId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(notification => notification.Estado, VacationAlertNotificationState.Enviada)
                        .SetProperty(notification => notification.EnviadaEl, clock.UtcStamp())
                        .SetProperty(notification => notification.Intentos, message.Intentos + 1)
                        .SetProperty(notification => notification.Error, (string?)null)
                        .SetProperty(notification => notification.ProximoIntentoEl, (DateTime?)null),
                        cancellationToken);
                sent++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                var attempts = await db.VacationAlertNotifications
                    .AsNoTracking()
                    .Where(notification => notification.NotificacionId == row.NotificationId)
                    .Select(notification => notification.Intentos)
                    .SingleAsync(cancellationToken);
                var nextAttempts = attempts + 1;
                var ambiguous = exception is not (MailDeliveryException or MailAuthenticationException or MailConfigurationException);
                var error = (ambiguous ? "AMBIGUO: " : "CONFIRMADO: ") + exception.Message;

                await db.VacationAlertNotifications
                    .Where(notification => notification.NotificacionId == row.NotificationId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(notification => notification.Estado, VacationAlertNotificationState.Error)
                        .SetProperty(notification => notification.Intentos, nextAttempts)
                        .SetProperty(notification => notification.Error, Truncate(error, 1000))
                        .SetProperty(notification => notification.ProximoIntentoEl, (DateTime?)null),
                        cancellationToken);
            }
        }

        return new VacationAlertDispatchResult(
            DryRun: false,
            Eligible: rows.Count,
            Claimed: claimed,
            Sent: sent,
            Failed: failed,
            Skipped: skipped,
            Candidates: [],
            Notes: null);
    }

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..length];
}
