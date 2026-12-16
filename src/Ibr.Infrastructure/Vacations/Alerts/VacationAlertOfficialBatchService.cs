using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Alerts;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>Gestión manual por lote, con confirmación temporal vinculada al usuario y al alcance revisado.</summary>
internal sealed class VacationAlertOfficialBatchService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    VacationAlertReportBuilder reportBuilder,
    IVacationAlertGenerationService generationService,
    IVacationAlertNotificationDispatcher dispatcher,
    IOptions<VacationAlertsOptions> options,
    TimeProvider clock,
    IImpersonationWriteGuard writeGuard,
    ILogger<VacationAlertOfficialBatchService> logger) : IVacationAlertOfficialBatchService
{
    private static readonly string[] ActiveAlertStates =
    [
        VacationAlertState.Abierta, VacationAlertState.EnPlazo, VacationAlertState.Recordatorio,
        VacationAlertState.Prorroga, VacationAlertState.Escalada
    ];
    private readonly ConcurrentDictionary<string, BatchSnapshot> snapshots = new(StringComparer.Ordinal);

    public async Task<VacationAlertOfficialRecipientsDto> GetRecipientsAsync(DateOnly period, CancellationToken cancellationToken = default)
    {
        var build = await BuildCurrentAsync(period, null, cancellationToken, generateEmail: false, generateAttachments: false);
        var ids = build.Aprobadores.Select(report => report.AprobadorEmployeeId).ToArray();
        var stored = await LoadStoredAsync(build.Periodo, ids, cancellationToken);
        var organization = await LoadOrganizationAsync(ids, cancellationToken);
        var rows = build.Aprobadores.Select(report => CreateRecipient(report, stored.GetValueOrDefault(report.AprobadorEmployeeId), organization)).ToList();
        var (canDispatch, blockedReason) = await GetDispatchReadinessAsync(cancellationToken);
        return new VacationAlertOfficialRecipientsDto(build.Periodo, rows,
            rows.Count(row => row.AlreadySent), rows.Count(row => row.State == VacationAlertOfficialState.Review),
            canDispatch, blockedReason);
    }

    public async Task<VacationAlertOfficialBatchPreviewDto> PrepareAsync(
        DateOnly period,
        IReadOnlyCollection<int> selectedApproverEmployeeIds,
        IReadOnlyCollection<int> excludedApproverEmployeeIds,
        int actorUserId,
        CancellationToken cancellationToken = default)
    {
        var selected = selectedApproverEmployeeIds.Where(id => id > 0).Distinct().ToArray();
        if (selected.Length == 0) throw new InvalidOperationException("Selecciona al menos un destinatario.");
        var directory = await GetRecipientsAsync(period, cancellationToken);
        var expectedExcluded = directory.Recipients.Where(row => row.CanSelect && !selected.Contains(row.ApproverEmployeeId))
            .Select(row => row.ApproverEmployeeId).Order().ToArray();
        if (!expectedExcluded.SequenceEqual(excludedApproverEmployeeIds.Where(id => id > 0).Distinct().Order()))
            throw new InvalidOperationException("La selección cambió durante la preparación. Actualiza los destinatarios y vuelve a revisar el lote.");
        var build = await BuildCurrentAsync(period, selected, cancellationToken);
        var stored = await LoadStoredAsync(build.Periodo, selected, cancellationToken);
        var organization = await LoadOrganizationAsync(selected, cancellationToken);
        var reports = build.Aprobadores.ToDictionary(report => report.AprobadorEmployeeId);
        var recipients = selected.Select(id =>
        {
            if (!reports.TryGetValue(id, out var report))
                throw new InvalidOperationException("Un destinatario ya no pertenece al directorio autorizado. Actualiza la lista.");
            var row = CreateRecipient(report, stored.GetValueOrDefault(id), organization);
            if (!row.CanSelect)
                throw new InvalidOperationException($"{row.Name} requiere revisión y no puede incluirse en este envío.");
            return row;
        }).ToArray();
        var selectedById = recipients.ToDictionary(row => row.ApproverEmployeeId);
        var fullList = directory.Recipients.Select(row =>
        {
            var current = selectedById.GetValueOrDefault(row.ApproverEmployeeId) ?? row;
            return current with { IncludedInBatch = selected.Contains(current.ApproverEmployeeId) };
        }).ToArray();

        var token = Guid.NewGuid().ToString("N");
        var messages = selected.ToDictionary(id => id, id =>
        {
            var existing = stored.GetValueOrDefault(id)?.Notification;
            var report = reports[id];
            return existing is null
                ? new FrozenMessage(report.AprobadorEmail ?? string.Empty, report.Asunto, report.CuerpoHtml)
                : new FrozenMessage(existing.Destinatario, existing.Asunto, existing.CuerpoHtml);
        });
        var snapshot = new BatchSnapshot(actorUserId, build.Periodo, clock.GetUtcNow().AddMinutes(20),
            reports, recipients.ToDictionary(row => row.ApproverEmployeeId), messages, selected);
        snapshots[token] = snapshot;
        PurgeExpiredSnapshots();
        return new VacationAlertOfficialBatchPreviewDto(token, build.Periodo, "Informe del día 15", fullList,
            selected.Length, directory.AlreadySent,
            expectedExcluded.Length,
            directory.RequiresReview, "HTML + PDF");
    }

    public Task<VacationAlertOfficialRecipientPreviewDto?> GetRecipientPreviewAsync(
        string confirmationToken, int approverEmployeeId, int actorUserId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetSnapshot(confirmationToken, actorUserId, out var snapshot)
            || !snapshot.Reports.TryGetValue(approverEmployeeId, out var report)) return Task.FromResult<VacationAlertOfficialRecipientPreviewDto?>(null);
        var message = snapshot.Messages[approverEmployeeId];
        var payload = VacationAlertPdfPayloadCodec.Extract(message.Html);
        var html = payload.Html.Replace("cid:ibr-ekos-logo",
            "data:image/png;base64," + Convert.ToBase64String(payload.Logo ?? []), StringComparison.OrdinalIgnoreCase)
            .Replace("cid:ibri-assistant",
                "data:image/png;base64," + Convert.ToBase64String(payload.Assistant ?? []), StringComparison.OrdinalIgnoreCase);
        return Task.FromResult<VacationAlertOfficialRecipientPreviewDto?>(new VacationAlertOfficialRecipientPreviewDto(
            approverEmployeeId, report.AprobadorNombre, message.Recipient, message.Subject,
            html, payload.Pdf is { Length: > 0 } bytes ? Convert.ToBase64String(bytes) : string.Empty));
    }
    public async Task<VacationAlertOfficialBatchResult> ConfirmAndSendAsync(
        string confirmationToken, int actorUserId, IProgress<VacationAlertOfficialBatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (!TryConsumeSnapshot(confirmationToken, actorUserId, out var snapshot))
            throw new InvalidOperationException("La confirmación venció o cambió de sesión. Revisa y prepara el lote nuevamente.");
        var batchId = Guid.NewGuid().ToString("N");
        var (canDispatch, blockedReason) = await GetDispatchReadinessAsync(cancellationToken);
        if (!canDispatch) throw new InvalidOperationException(blockedReason ?? "El envío oficial está deshabilitado.");

        await EnsureStillAuthorizedAsync(snapshot, cancellationToken);
        var newIds = snapshot.Recipients.Values.Where(row => row.State == VacationAlertOfficialState.Ready)
            .Select(row => row.ApproverEmployeeId).ToArray();
        var generatedNotificationIds = new Dictionary<int, int>();
        var generatedCount = 0;
        if (newIds.Length > 0)
        {
            var currentBuild = await BuildCurrentAsync(snapshot.Period, newIds, cancellationToken, generateAttachments: false);
            var currentReports = currentBuild.Aprobadores.ToDictionary(item => item.AprobadorEmployeeId);
            foreach (var id in newIds)
            {
                var frozen = snapshot.Reports[id];
                var currentReport = currentReports.GetValueOrDefault(id);
                if (currentReport is null || !SameScope(frozen, currentReport)
                    || !string.Equals(Hash(VacationAlertPdfPayloadCodec.Extract(frozen.CuerpoHtml).Html), Hash(currentReport.CuerpoHtml), StringComparison.Ordinal)
                    || !string.Equals(frozen.AprobadorEmail, currentReport.AprobadorEmail, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("El informe o su alcance cambió desde la revisión. Prepara el lote otra vez.");
            }
            var generated = await generationService.GenerateAsync(new VacationAlertGenerationRequest(snapshot.Period, false, newIds), cancellationToken);
            generatedCount = generated.AlertasCreadas;
            var generatedById = generated.Alertas.ToDictionary(item => item.AprobadorEmployeeId);
            var invalidGeneratedIds = new List<int>();
            foreach (var id in newIds)
            {
                if (!generatedById.TryGetValue(id, out var report) || report.NotificationId is not { } generatedId
                    || !snapshot.Messages.TryGetValue(id, out var message)
                    || !string.Equals(report.AprobadorEmail, message.Recipient, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(report.Asunto, message.Subject, StringComparison.Ordinal)
                    || !string.Equals(Hash(report.CuerpoHtml), Hash(message.Html), StringComparison.Ordinal))
                {
                    invalidGeneratedIds.Add(id);
                    continue;
                }
                generatedNotificationIds[id] = generatedId;
            }
            if (invalidGeneratedIds.Count > 0)
            {
                var cancelIds = generated.Alertas.Where(item => invalidGeneratedIds.Contains(item.AprobadorEmployeeId))
                    .Select(item => item.NotificationId).Where(id => id.HasValue).Select(id => id!.Value).ToArray();
                await CancelUnsentAsync(cancelIds, "El contenido generado difiere de la vista previa confirmada; requiere revisión.", cancellationToken);
                throw new InvalidOperationException("El informe cambió durante la generación. Se bloqueó el lote; prepara una revisión nueva.");
            }
        }

        var notificationIds = snapshot.Recipients.Values.Select(recipient =>
        {
            if (recipient.State == VacationAlertOfficialState.Ready)
            {
                var generatedId = generatedNotificationIds.GetValueOrDefault(recipient.ApproverEmployeeId);
                if (generatedId <= 0) throw new InvalidOperationException("Falta el ID persistido del informe generado.");
                return generatedId;
            }
            return recipient.NotificationId ?? throw new InvalidOperationException("Falta el ID congelado del informe seleccionado.");
        }).ToArray();
        var maxPerRun = Math.Clamp(options.Value.MaxPorCorrida, 1, 500);
        var sent = 0;
        var failed = 0;
        var skipped = 0;
        try
        {
            var chunks = notificationIds.Chunk(maxPerRun).ToArray();
            var completed = 0;
            foreach (var chunk in chunks)
            {
                var (ready, reason) = await GetDispatchReadinessAsync(cancellationToken);
                if (!ready) throw new InvalidOperationException(reason ?? "El envío oficial se deshabilitó durante el lote.");
                await EnsureStillAuthorizedAsync(snapshot, cancellationToken);
                var result = await dispatcher.DispatchAsync(
                    new VacationAlertDispatchRequest(false, chunk.Length, chunk), cancellationToken);
                sent += result.Sent;
                failed += result.Failed;
                skipped += result.Skipped;
                completed += chunk.Length;
                progress?.Report(new VacationAlertOfficialBatchProgress(
                    Math.Min(completed, notificationIds.Length), notificationIds.Length, sent, failed, skipped));
            }
        }
        catch
        {
            await CancelUnsentAsync(notificationIds, "El destinatario o el alcance cambiaron después de la confirmación.", cancellationToken);
            throw;
        }

        var review = await CountReviewAsync(notificationIds, cancellationToken);
        logger.LogInformation("Lote vacacional oficial {BatchId} confirmado por usuario {ActorUserId}, ciclo {Period}; notificaciones {NotificationIds}; enviados {Sent}, fallidos {Failed}, revisión {Review}, omitidos {Skipped}.",
            batchId, actorUserId, snapshot.Period, notificationIds, sent, failed, review, skipped);
        return new VacationAlertOfficialBatchResult(batchId, snapshot.Period,
            snapshot.Recipients.Count, generatedCount, sent, failed, review, skipped,
            options.Value.EnvioHabilitado ? "Lote procesado. Consulta el historial para ver cada resultado." : "El envío permanece deshabilitado; no se enviaron correos.");
    }

    public async Task<VacationAlertOfficialBatchResult> RetryConfirmedFailuresAsync(
        IReadOnlyCollection<int> notificationIds, int actorUserId, CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        var (canDispatch, blockedReason) = await GetDispatchReadinessAsync(cancellationToken);
        if (!canDispatch) throw new InvalidOperationException(blockedReason ?? "El envío oficial está deshabilitado.");
        var ids = notificationIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) throw new InvalidOperationException("Selecciona fallos confirmados para reintentar.");
        List<RetryRow> rows;
        await using (var db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            rows = await db.VacationAlertNotifications.AsNoTracking()
                .Where(item => ids.Contains(item.NotificacionId))
                .Select(item => new RetryRow(item.NotificacionId, item.Estado, item.Error, item.Destinatario,
                    item.ProgramadaEl, item.Intentos, item.Alert.Periodo, item.Alert.AprobadorEmployeeId,
                    item.Alert.AprobadorEmail, item.Alert.Estado))
                .ToListAsync(cancellationToken);
        }
        if (rows.Count != ids.Length || rows.Any(row => row.Estado != VacationAlertNotificationState.Error
            || row.Error == null || !row.Error.StartsWith("CONFIRMADO: ", StringComparison.Ordinal)
            || row.Intentos >= Math.Max(1, options.Value.MaxIntentos)))
            throw new InvalidOperationException("Solo se pueden reintentar fallos explícitamente confirmados por el proveedor.");

        var grouped = rows.GroupBy(row => row.Periodo);
        foreach (var group in grouped)
        {
            var current = await BuildCurrentAsync(group.Key, group.Select(row => row.AprobadorEmployeeId).Distinct().ToArray(), cancellationToken);
            var byId = current.Aprobadores.ToDictionary(report => report.AprobadorEmployeeId);
            foreach (var row in group)
            {
                if (!byId.TryGetValue(row.AprobadorEmployeeId, out var report))
                    throw new InvalidOperationException("El alcance autorizado cambió; el informe requiere una nueva revisión.");
                if (!string.Equals(row.Destinatario, report.AprobadorEmail, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(row.AlertEmail, report.AprobadorEmail, StringComparison.OrdinalIgnoreCase)
                    || !ActiveAlertStates.Contains(row.AlertState)
                    || row.ProgramadaEl < clock.UtcStamp().AddDays(-Math.Max(0, options.Value.MaxAgeDias)))
                    throw new InvalidOperationException("La cuenta, vigencia o estado cambió; el informe requiere una nueva revisión.");
                await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
                var alert = await db.VacationAlerts.AsNoTracking().Include(item => item.Detalles)
                    .SingleAsync(item => item.Periodo == group.Key && item.AprobadorEmployeeId == row.AprobadorEmployeeId
                        && item.Tipo == VacationAlertType.Riesgo, cancellationToken);
                if (!SameScope(alert.Detalles.Select(detail => detail.EmployeeId), report))
                    throw new InvalidOperationException("El alcance autorizado cambió; el informe requiere una nueva revisión.");
            }
        }

        var period = rows[0].Periodo;
        await using (var db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            await db.VacationAlertNotifications.Where(item => ids.Contains(item.NotificacionId)
                    && item.Estado == VacationAlertNotificationState.Error && item.Error!.StartsWith("CONFIRMADO: "))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Estado, VacationAlertNotificationState.Pendiente)
                    .SetProperty(item => item.Error, (string?)null)
                    .SetProperty(item => item.ProximoIntentoEl, clock.UtcStamp()), cancellationToken);
        }
        var outcomes = new List<VacationAlertDispatchResult>();
        foreach (var chunk in ids.Chunk(Math.Clamp(options.Value.MaxPorCorrida, 1, 500)))
        {
            var (ready, reason) = await GetDispatchReadinessAsync(cancellationToken);
            if (!ready) throw new InvalidOperationException(reason ?? "El envío oficial se deshabilitó durante el reintento.");
            await EnsureRetryStillAuthorizedAsync(chunk, cancellationToken);
            outcomes.Add(await dispatcher.DispatchAsync(new VacationAlertDispatchRequest(false, chunk.Length, chunk), cancellationToken));
        }
        var retryBatchId = Guid.NewGuid().ToString("N");
        logger.LogInformation("Reintento vacacional confirmado {BatchId} por usuario {ActorUserId}; notificaciones {NotificationIds}; enviados {Sent}, fallidos {Failed}, omitidos {Skipped}.",
            retryBatchId, actorUserId, ids, outcomes.Sum(item => item.Sent), outcomes.Sum(item => item.Failed), outcomes.Sum(item => item.Skipped));
        return new VacationAlertOfficialBatchResult(retryBatchId, period, ids.Length, 0,
            outcomes.Sum(item => item.Sent), outcomes.Sum(item => item.Failed), 0, outcomes.Sum(item => item.Skipped),
            "Reintento procesado. Consulta el historial para ver cada resultado.");
    }

    private async Task<VacationAlertReportBuildResult> BuildCurrentAsync(DateOnly period, IReadOnlyCollection<int>? ids,
        CancellationToken cancellationToken, bool generateEmail = true, bool generateAttachments = true)
    {
        var build = await reportBuilder.BuildAsync(period, ids, cancellationToken,
            generateEmail: generateEmail, generateAttachments: generateAttachments);
        return build;
    }

    private async Task<Dictionary<int, StoredAlert>> LoadStoredAsync(DateOnly period, IReadOnlyCollection<int> approverIds, CancellationToken cancellationToken)
    {
        if (approverIds.Count == 0) return [];
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.VacationAlerts.AsNoTracking()
            .Include(alert => alert.Detalles).Include(alert => alert.Notificaciones)
            .Where(alert => alert.Periodo == period && alert.Tipo == VacationAlertType.Riesgo && approverIds.Contains(alert.AprobadorEmployeeId))
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(alert => alert.AprobadorEmployeeId, alert => new StoredAlert(alert,
            alert.Notificaciones.Where(item => item.TipoEvento == VacationAlertNotificationEvent.Inicial)
                .OrderByDescending(item => item.NotificacionId).FirstOrDefault()));
    }

    private async Task<Dictionary<int, OrgInfo>> LoadOrganizationAsync(IReadOnlyCollection<int> ids, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Employees.AsNoTracking().Where(employee => ids.Contains(employee.EmployeeId))
            .Select(employee => new { employee.EmployeeId, Area = employee.Area == null ? null : employee.Area.Name,
                Position = employee.Cargo == null ? null : employee.Cargo.Name })
            .ToDictionaryAsync(item => item.EmployeeId, item => new OrgInfo(item.Area, item.Position), cancellationToken);
    }

    private VacationAlertOfficialRecipientDto CreateRecipient(VacationAlertApproverReport report, StoredAlert? stored, IReadOnlyDictionary<int, OrgInfo> organization)
    {
        var id = report.AprobadorEmployeeId;
        var info = organization.GetValueOrDefault(id) ?? new OrgInfo(null, null);
        var notification = stored?.Notification;
        var state = VacationAlertOfficialState.Ready;
        var reason = (string?)null;
        var canSelect = true;
        var sent = false;
        if (report.Bloqueados.Count > 0 || string.IsNullOrWhiteSpace(report.AprobadorEmail))
        {
            state = VacationAlertOfficialState.Review;
            var blockedReasons = report.Bloqueados.Select(item => $"{item.FullName}: {item.Motivo}").Distinct().ToArray();
            reason = blockedReasons.Length > 0
                ? string.Join(" ", blockedReasons)
                : "No se encontró un correo corporativo vigente para el destinatario.";
            canSelect = false;
        }
        else if (stored is not null && notification is not null)
        {
            if (!SameScope(stored.Alert.Detalles.Select(detail => detail.EmployeeId), report)
                || !string.Equals(stored.Alert.AprobadorEmail, report.AprobadorEmail, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(notification.Destinatario, report.AprobadorEmail, StringComparison.OrdinalIgnoreCase))
            { state = VacationAlertOfficialState.Review; reason = "Cambió el destinatario o su alcance desde el informe congelado."; canSelect = false; }
            else if (notification.Estado == VacationAlertNotificationState.Enviada)
            { state = VacationAlertOfficialState.Sent; sent = true; canSelect = false; }
            else if (notification.Estado == VacationAlertNotificationState.Enviando)
            {
                var stale = notification.ProximoIntentoEl is { } leaseEnds && leaseEnds <= clock.UtcStamp();
                state = stale ? VacationAlertOfficialState.Review : VacationAlertOfficialState.Processing;
                reason = stale ? "El intento quedó sin resultado confirmado. Verifica el buzón antes de tomar otra acción." : null;
                canSelect = false;
            }
            else if (notification.Estado == VacationAlertNotificationState.Pendiente)
            {
                var min = clock.UtcStamp().AddDays(-Math.Max(0, options.Value.MaxAgeDias));
                if (!ActiveAlertStates.Contains(stored.Alert.Estado) || notification.ProgramadaEl < min)
                { state = VacationAlertOfficialState.Review; reason = "El informe venció o la alerta ya no está activa."; canSelect = false; }
                else state = VacationAlertOfficialState.Pending;
            }
            else if (notification.Estado == VacationAlertNotificationState.Error
                && notification.Error?.StartsWith("CONFIRMADO: ", StringComparison.Ordinal) == true)
            {
                state = notification.Intentos < Math.Max(1, options.Value.MaxIntentos)
                    ? VacationAlertOfficialState.Error : VacationAlertOfficialState.Review;
                reason = state == VacationAlertOfficialState.Review ? "El informe alcanzó el máximo de intentos configurado." : null;
                canSelect = false;
            }
            else
            { state = VacationAlertOfficialState.Review; reason = "El resultado del proveedor requiere revisión antes de reintentar."; canSelect = false; }
        }
        else if (stored is not null)
        {
            state = VacationAlertOfficialState.Review; reason = "La alerta no tiene un informe inicial disponible en el outbox."; canSelect = false;
        }
        return new VacationAlertOfficialRecipientDto(id, report.AprobadorNombre, report.AprobadorEmail ?? "", info.Area, info.Position,
            report.Periodo, "Informe del día 15", state, StateLabel(state), notification?.NotificacionId, canSelect, sent, reason);
    }

    private async Task EnsureStillAuthorizedAsync(BatchSnapshot snapshot, CancellationToken cancellationToken)
    {
        var build = await BuildCurrentAsync(snapshot.Period, snapshot.SelectedIds, cancellationToken);
        var current = build.Aprobadores.ToDictionary(report => report.AprobadorEmployeeId);
        var stored = await LoadStoredAsync(snapshot.Period, snapshot.SelectedIds, cancellationToken);
        foreach (var pair in snapshot.Recipients)
        {
            if (!current.TryGetValue(pair.Key, out var report)
                || !string.Equals(report.AprobadorEmail, pair.Value.Email, StringComparison.OrdinalIgnoreCase)
                || !SameScope(snapshot.Reports[pair.Key], report))
                throw new InvalidOperationException("Cambió la cuenta o el alcance autorizado de un destinatario. El lote se bloqueó; genera una revisión nueva.");
            if (stored.TryGetValue(pair.Key, out var saved)
                && (!SameScope(saved.Alert.Detalles.Select(detail => detail.EmployeeId), report)
                    || !string.Equals(saved.Alert.AprobadorEmail, pair.Value.Email, StringComparison.OrdinalIgnoreCase)
                    || !ActiveAlertStates.Contains(saved.Alert.Estado)
                    || saved.Notification is null
                    || saved.Notification.ProgramadaEl < clock.UtcStamp().AddDays(-Math.Max(0, options.Value.MaxAgeDias))))
                throw new InvalidOperationException("El informe congelado ya no corresponde al destinatario o alcance actual.");
            if (stored.TryGetValue(pair.Key, out saved))
            {
                if (saved.Notification is null || saved.Notification.Estado != VacationAlertNotificationState.Pendiente
                    || !snapshot.Messages.TryGetValue(pair.Key, out var frozen)
                    || !string.Equals(saved.Notification.Destinatario, frozen.Recipient, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(saved.Notification.Asunto, frozen.Subject, StringComparison.Ordinal)
                    || !string.Equals(Hash(saved.Notification.CuerpoHtml), Hash(frozen.Html), StringComparison.Ordinal))
                    throw new InvalidOperationException("El estado o contenido congelado cambió desde la revisión. Prepara el lote nuevamente.");
            }
        }
    }

    private async Task EnsureRetryStillAuthorizedAsync(IReadOnlyCollection<int> ids, CancellationToken cancellationToken)
    {
        List<VacationAlertNotification> notifications;
        await using (var db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            notifications = await db.VacationAlertNotifications.AsNoTracking()
                .Include(item => item.Alert).ThenInclude(alert => alert.Detalles)
                .Where(item => ids.Contains(item.NotificacionId))
                .ToListAsync(cancellationToken);
        }
        if (notifications.Count != ids.Count || notifications.Any(item => item.Estado != VacationAlertNotificationState.Pendiente))
            throw new InvalidOperationException("El estado del reintento cambió; actualiza la lista antes de continuar.");

        foreach (var group in notifications.GroupBy(item => item.Alert.Periodo))
        {
            var build = await BuildCurrentAsync(group.Key, group.Select(item => item.Alert.AprobadorEmployeeId).Distinct().ToArray(), cancellationToken);
            var reports = build.Aprobadores.ToDictionary(report => report.AprobadorEmployeeId);
            foreach (var notification in group)
            {
                if (!reports.TryGetValue(notification.Alert.AprobadorEmployeeId, out var report)
                    || !string.Equals(notification.Destinatario, report.AprobadorEmail, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(notification.Alert.AprobadorEmail, report.AprobadorEmail, StringComparison.OrdinalIgnoreCase)
                    || !ActiveAlertStates.Contains(notification.Alert.Estado)
                    || notification.ProgramadaEl < clock.UtcStamp().AddDays(-Math.Max(0, options.Value.MaxAgeDias))
                    || !SameScope(notification.Alert.Detalles.Select(detail => detail.EmployeeId), report))
                {
                    await CancelUnsentAsync(ids, "El destinatario o su alcance cambió antes del reintento; requiere revisión.", cancellationToken);
                    throw new InvalidOperationException("El destinatario o su alcance cambió. El reintento se bloqueó para revisión.");
                }
            }
        }
    }

    private async Task<int> CountReviewAsync(IReadOnlyCollection<int> ids, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.VacationAlertNotifications.AsNoTracking().CountAsync(item => ids.Contains(item.NotificacionId)
            && item.Estado == VacationAlertNotificationState.Error && item.Error!.StartsWith("AMBIGUO: "), cancellationToken);
    }

    private async Task<(bool CanDispatch, string? Reason)> GetDispatchReadinessAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.EnvioHabilitado)
            return (false, "El envío oficial está deshabilitado por configuración.");
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var endpoints = await db.IntegrationEndpoints.AsNoTracking()
            .Where(item => item.Code == "vacation-alerts-send" && item.Connection.Provider == IntegrationProvider.Internal)
            .Select(item => new { item.IsEnabled, ConnectionEnabled = item.Connection.IsEnabled })
            .ToListAsync(cancellationToken);
        if (endpoints.Count == 0) return (false, "No está configurado el proceso vacation-alerts-send.");
        if (!endpoints.Any(endpoint => endpoint.IsEnabled && endpoint.ConnectionEnabled))
            return (false, "El proceso o su conexión están deshabilitados en la configuración de integraciones.");
        return (true, null);
    }

    private async Task CancelUnsentAsync(IReadOnlyCollection<int> ids, string reason, CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return;
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await db.VacationAlertNotifications.Where(item => ids.Contains(item.NotificacionId)
                && item.Estado == VacationAlertNotificationState.Pendiente)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Estado, VacationAlertNotificationState.Cancelada)
                .SetProperty(item => item.Error, reason), cancellationToken);
    }

    private static bool SameScope(VacationAlertApproverReport first, VacationAlertApproverReport second) =>
        first.Colaboradores.Select(item => item.EmployeeId).Order().SequenceEqual(second.Colaboradores.Select(item => item.EmployeeId).Order());

    private static bool SameScope(IEnumerable<int> savedIds, VacationAlertApproverReport report) =>
        savedIds.Order().SequenceEqual(report.Colaboradores.Select(item => item.EmployeeId).Order());

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string StateLabel(string state) => state switch
    {
        VacationAlertOfficialState.Ready => "Disponible",
        VacationAlertOfficialState.Pending => "Pendiente",
        VacationAlertOfficialState.Processing => "Procesando",
        VacationAlertOfficialState.Sent => "Enviado",
        VacationAlertOfficialState.Error => "Error confirmado",
        _ => VacationAlertOfficialState.Review
    };
    private bool TryGetSnapshot(string token, int actor, out BatchSnapshot snapshot) =>
        snapshots.TryGetValue(token, out snapshot!) && snapshot.ActorUserId == actor && snapshot.ExpiresAt > clock.GetUtcNow();
    private bool TryConsumeSnapshot(string token, int actor, out BatchSnapshot snapshot) =>
        TryGetSnapshot(token, actor, out snapshot) && snapshots.TryRemove(token, out snapshot!);
    private void PurgeExpiredSnapshots()
    {
        foreach (var item in snapshots.Where(pair => pair.Value.ExpiresAt <= clock.GetUtcNow())) snapshots.TryRemove(item.Key, out _);
    }

    private sealed record OrgInfo(string? Area, string? Position);
    private sealed record RetryRow(int NotificationId, string Estado, string? Error, string Destinatario,
        DateTime ProgramadaEl, int Intentos, DateOnly Periodo, int AprobadorEmployeeId,
        string? AlertEmail, string AlertState);
    private sealed record StoredAlert(VacationAlert Alert, VacationAlertNotification? Notification);
    private sealed record FrozenMessage(string Recipient, string Subject, string Html);
    private sealed record BatchSnapshot(int ActorUserId, DateOnly Period, DateTimeOffset ExpiresAt,
        IReadOnlyDictionary<int, VacationAlertApproverReport> Reports,
        IReadOnlyDictionary<int, VacationAlertOfficialRecipientDto> Recipients,
        IReadOnlyDictionary<int, FrozenMessage> Messages,
        IReadOnlyCollection<int> SelectedIds);
}
