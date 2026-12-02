using Ibr.Application.Vacations.Alerts;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations.Alerts;

internal sealed class VacationAlertQueryService(
    IDbContextFactory<IbrDbContext> dbContextFactory) : IVacationAlertQueryService
{
    public async Task<VacationAlertsPageDto> GetPageAsync(
        VacationAlertsQuery query,
        int currentEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        if (!unrestricted && currentEmployeeId <= 0)
        {
            return new VacationAlertsPageDto(null, [], []);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var scope = db.VacationAlerts
            .AsNoTracking()
            .Where(alert => alert.Aprobador.Status == "activo");
        if (!unrestricted)
        {
            scope = scope.Where(alert => alert.AprobadorEmployeeId == currentEmployeeId);
        }

        var periods = (await scope
                .Select(alert => alert.Periodo)
                .Distinct()
                .ToListAsync(cancellationToken))
            .OrderByDescending(period => period)
            .ToList();

        if (periods.Count == 0)
        {
            return new VacationAlertsPageDto(null, [], []);
        }

        var selected = query.Periodo is { } requested && periods.Contains(requested)
            ? requested
            : periods[0];

        var alerts = await scope
            .Where(alert => alert.Periodo == selected)
            .Include(alert => alert.Aprobador)
            .Include(alert => alert.Detalles)
            .Include(alert => alert.Notificaciones)
            .AsSplitQuery()
            .OrderBy(alert => alert.Tipo)
            .ThenBy(alert => alert.Aprobador.FullName)
            .ToListAsync(cancellationToken);

        var rows = alerts.Select(alert =>
        {
            var lastNotification = alert.Notificaciones
                .Select(notification => (DateTime?)(notification.EnviadaEl ?? notification.ProgramadaEl))
                .OrderByDescending(date => date)
                .FirstOrDefault();

            return new VacationAlertListItemDto(
                alert.AlertId,
                alert.Tipo,
                alert.AprobadorEmployeeId,
                alert.Aprobador.FullName,
                alert.AprobadorEmail,
                alert.Etapa,
                alert.Estado,
                alert.DiasRiesgoTotal,
                alert.DiasPlanificados,
                alert.DiasEjecutados,
                alert.DiasDevengoTotal,
                alert.FechaVencePlan,
                alert.FechaVenceEjecucion,
                alert.Detalles.Count,
                alert.Notificaciones.Count,
                lastNotification);
        }).ToList();

        return new VacationAlertsPageDto(
            selected,
            periods.Select(period => new VacationAlertPeriodDto(period.Year, period.Month)).ToList(),
            rows);
    }

    public async Task<VacationAlertDetailDto?> GetDetailAsync(
        int alertId,
        int currentEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        if (alertId <= 0 || (!unrestricted && currentEmployeeId <= 0))
        {
            return null;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var alert = await db.VacationAlerts
            .AsNoTracking()
            .Include(item => item.Aprobador)
            .Include(item => item.Gerente)
            .Include(item => item.Detalles)
                .ThenInclude(detail => detail.Employee)
            .Include(item => item.Detalles)
                .ThenInclude(detail => detail.BossActual)
            .Include(item => item.Notificaciones)
            .AsSplitQuery()
            .FirstOrDefaultAsync(item => item.AlertId == alertId
                                         && item.Aprobador.Status == "activo", cancellationToken);

        if (alert is null) return null;
        if (!unrestricted && alert.AprobadorEmployeeId != currentEmployeeId) return null;

        var employees = alert.Detalles
            .Where(detail => detail.Employee.Status == "activo")
            .OrderByDescending(detail => detail.DiasRiesgo)
            .ThenBy(detail => detail.Employee.FullName, StringComparer.CurrentCultureIgnoreCase)
            .Select(detail => new VacationAlertEmployeeDto(
                detail.EmployeeId,
                detail.Employee.FullName,
                detail.Employee.Email,
                detail.BossActual?.FullName,
                detail.Clasificacion,
                detail.DiasRiesgo,
                detail.DiasDevengo,
                detail.DiasPlanificados,
                detail.DiasEjecutados,
                detail.Estado))
            .ToList();

        var notifications = alert.Notificaciones
            .OrderByDescending(notification => notification.CreatedAt)
            .Select(notification => new VacationAlertNotificationDto(
                notification.NotificacionId,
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
                notification.CreatedAt))
            .ToList();

        return new VacationAlertDetailDto(
            alert.AlertId,
            alert.Periodo,
            alert.Tipo,
            alert.AprobadorEmployeeId,
            alert.Aprobador.FullName,
            alert.AprobadorEmail,
            alert.Gerente?.FullName,
            alert.Etapa,
            alert.Estado,
            alert.DiasRiesgoTotal,
            alert.DiasPlanificados,
            alert.DiasEjecutados,
            alert.DiasDevengoTotal,
            alert.FechaInicio,
            alert.FechaVencePlan,
            alert.FechaVenceEjecucion,
            employees,
            notifications);
    }
}
