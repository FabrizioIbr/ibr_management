using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Alerts;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>
/// Barrido del informe inicial. Se alimenta del Ledger V2 vigente a través de
/// <see cref="VacationAlertReportBuilder"/>, no de los snapshots operativos de Indicadores V1.
/// Solo crea alertas de riesgo (crítico, alto y regularización); no genera devengo.
/// </summary>
internal sealed class VacationAlertGenerationService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    VacationAlertReportBuilder reportBuilder,
    IImpersonationWriteGuard writeGuard) : IVacationAlertGenerationService
{
    public async Task<VacationAlertGenerationResult> GenerateAsync(
        VacationAlertGenerationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!request.DryRun)
        {
            await writeGuard.EnsureCanWriteAsync(cancellationToken);
        }

        var period = VacationAlertCalendar.PeriodoDe(request.Periodo);
        var now = clock.UtcStamp();
        var requestedApprovers = request.AprobadorEmployeeIds?.Distinct().ToArray();
        var build = await reportBuilder.BuildAsync(period, requestedApprovers, cancellationToken);
        if (requestedApprovers is { Length: > 0 })
        {
            var eligibleIds = build.Aprobadores.Select(report => report.AprobadorEmployeeId).ToHashSet();
            var notEligible = requestedApprovers.Where(id => !eligibleIds.Contains(id)).ToArray();
            if (notEligible.Length > 0)
            {
                throw new InvalidOperationException(
                    $"No se generó ningún informe: {notEligible.Length} destinatario(s) ya no son elegibles en el alcance actual.");
            }
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existing = (await db.VacationAlerts
                .AsNoTracking()
                .Where(alert => alert.Periodo == build.Periodo)
                .Select(alert => new
                {
                    alert.Tipo,
                    alert.AprobadorEmployeeId,
                    NotificationId = alert.Notificaciones.Where(notification => notification.TipoEvento == VacationAlertNotificationEvent.Inicial)
                        .OrderByDescending(notification => notification.NotificacionId)
                        .Select(notification => (int?)notification.NotificacionId).FirstOrDefault()
                })
                .ToListAsync(cancellationToken))
            .ToDictionary(alert => (alert.Tipo, alert.AprobadorEmployeeId), alert => alert.NotificationId);

        var previews = new List<VacationAlertPreview>();
        var newlyCreatedNotifications = new Dictionary<int, VacationAlertNotification>();
        var created = 0;
        var existingCount = 0;
        var detailsCreated = 0;
        var notificationsCreated = 0;

        foreach (var report in build.Aprobadores)
        {
            var details = report.Colaboradores
                .Select(item => new VacationAlertDetailPreview(
                    item.EmployeeId,
                    item.FullName,
                    item.BossEmployeeId,
                    item.Risk.Clasificacion,
                    item.Risk.DiasRiesgo,
                    0m,
                    item.Risk.DiasPlanificadosValidos,
                    item.Risk.DiasRegistradosBuk,
                    DetailState(item.Risk)))
                .ToList();

            var blocked = report.Bloqueados
                .Select(item => new VacationAlertBlockedPreview(item.EmployeeId, item.FullName, item.Motivo))
                .ToList();

            var preview = new VacationAlertPreview(
                VacationAlertType.Riesgo,
                report.AprobadorEmployeeId,
                report.AprobadorNombre,
                report.AprobadorEmail,
                report.GerenteEmployeeId,
                report.DiasRiesgoTotal,
                report.DiasPlanificados,
                report.DiasRegistrados,
                0m,
                report.Periodo,
                report.FechaLimitePlanificacion,
                report.FechaLimiteRegistroBuk,
                report.Asunto,
                details)
            {
                CuerpoHtml = report.CuerpoHtml,
                DiasRegistrados = report.DiasRegistrados,
                DiasAprobados = report.DiasAprobados,
                CoberturaRiesgo = report.CoberturaRiesgo,
                FechaInforme = report.FechaInforme,
                Bloqueados = blocked
            };

            var alreadyExists = existing.TryGetValue((VacationAlertType.Riesgo, report.AprobadorEmployeeId), out var existingNotificationId);
            if (alreadyExists) existingCount++;

            if (alreadyExists)
            {
                previews.Add(preview with { NotificationId = existingNotificationId });
                continue;
            }

            if (request.DryRun)
            {
                previews.Add(preview);
                created++;
                detailsCreated += details.Count;
                notificationsCreated++;
                continue;
            }

            var alert = new VacationAlert
            {
                Periodo = report.Periodo,
                Tipo = VacationAlertType.Riesgo,
                AprobadorEmployeeId = report.AprobadorEmployeeId,
                AprobadorEmail = report.AprobadorEmail,
                AprobadorOriginalEmployeeId = report.AprobadorEmployeeId,
                AprobadorDesdeEl = now,
                GerenteEmployeeId = report.GerenteEmployeeId,
                Etapa = VacationAlertStage.Planificacion,
                Estado = VacationAlertState.Abierta,
                DiasRiesgoTotal = report.DiasRiesgoTotal,
                DiasPlanificados = report.DiasPlanificados,
                DiasEjecutados = report.DiasRegistrados,
                DiasDevengoTotal = 0m,
                FechaInicio = report.Periodo,
                FechaVencePlan = report.FechaLimitePlanificacion,
                FechaVenceEjecucion = report.FechaLimiteRegistroBuk,
                CreatedAt = now,
                UpdatedAt = now
            };

            foreach (var item in report.Colaboradores)
            {
                alert.Detalles.Add(new VacationAlertDetail
                {
                    EmployeeId = item.EmployeeId,
                    BossEmployeeIdActual = item.BossEmployeeId,
                    Clasificacion = item.Risk.Clasificacion,
                    DiasRiesgo = item.Risk.DiasRiesgo,
                    DiasDevengo = 0m,
                    DiasPlanificados = item.Risk.DiasPlanificadosValidos,
                    DiasEjecutados = item.Risk.DiasRegistradosBuk,
                    Estado = DetailState(item.Risk),
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }

            alert.Notificaciones.Add(new VacationAlertNotification
            {
                TipoEvento = VacationAlertNotificationEvent.Inicial,
                Destinatario = report.AprobadorEmail!,
                Asunto = report.Asunto,
                CuerpoHtml = report.CuerpoHtml,
                Estado = VacationAlertNotificationState.Pendiente,
                ProgramadaEl = now,
                Intentos = 0,
                ClaveIdempotencia = BuildIdempotencyKey(report.Periodo, VacationAlertType.Riesgo, report.AprobadorEmployeeId),
                CreatedAt = now
            });

            db.VacationAlerts.Add(alert);
            newlyCreatedNotifications[report.AprobadorEmployeeId] = alert.Notificaciones.Single();
            previews.Add(preview);
            created++;
            detailsCreated += details.Count;
            notificationsCreated++;
        }

        if (!request.DryRun && db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        previews = previews.Select(preview => newlyCreatedNotifications.TryGetValue(preview.AprobadorEmployeeId, out var notification)
            ? preview with { NotificationId = notification.NotificacionId }
            : preview).ToList();

        return new VacationAlertGenerationResult(
            build.Periodo,
            request.DryRun,
            created,
            existingCount,
            detailsCreated,
            notificationsCreated,
            previews,
            build.SinAprobador)
        {
            Bloqueados = build.Bloqueados
                .Select(item => new VacationAlertBlockedPreview(item.EmployeeId, item.FullName, item.Motivo))
                .ToList()
        };
    }

    private static string DetailState(VacationAlertEmployeeRisk risk) =>
        risk.DiasPendientes <= 0m
            ? VacationAlertDetailState.Ejecutado
            : risk.CoberturaUnica > 0m
                ? VacationAlertDetailState.Parcial
                : VacationAlertDetailState.Pendiente;

    private static string BuildIdempotencyKey(DateOnly period, string type, int approverEmployeeId) =>
        $"vacaciones-alerta:{period:yyyyMMdd}:{type}:{approverEmployeeId}:inicial";

}
