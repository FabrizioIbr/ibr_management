using Cronos;
using Ibr.Application.Vacations.Communication;

namespace Ibr.Web.Components.Portals.ControlVacaciones;

/// <summary>Presentación del estado del cron de vacaciones en America/Lima.</summary>
public static class PlanificacionSyncUi
{
    private static readonly TimeZoneInfo Lima = ResolveLima();

    public static string LastSuccess(PlanificacionSyncStatusDto sync) =>
        sync.LastSuccessAtUtc is { } date ? ToLima(date).ToString("dd/MM/yyyy HH:mm") : "Sin sincronización exitosa registrada";

    public static string LastAttempt(PlanificacionSyncStatusDto sync) =>
        sync.LastAttemptAtUtc is { } date ? ToLima(date).ToString("dd/MM/yyyy HH:mm") : "Sin intentos registrados";

    public static string NextRun(PlanificacionSyncStatusDto sync, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(sync.CronExpression)) return "Sin programación";
        try
        {
            var cron = CronExpression.Parse(sync.CronExpression.Trim());
            var next = cron.GetNextOccurrence(utcNow, Lima, inclusive: false);
            return next is null ? "Sin próxima ejecución" : ToLima(next.Value).ToString("dd/MM/yyyy HH:mm");
        }
        catch (Exception exception) when (exception is CronFormatException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return "Programación inválida";
        }
    }

    public static string StatusLabel(PlanificacionSyncStatusDto sync) =>
        sync.IsRunning
            ? "Sincronización en curso"
            : sync.LastFailureAtUtc is { } failed && (sync.LastSuccessAtUtc is null || failed > sync.LastSuccessAtUtc)
                ? "Última sincronización fallida"
                : sync.LastSuccessAtUtc is null
                    ? "Información todavía no actualizada"
                    : "Sincronización exitosa";

    /// <summary>Un fallo solo cuenta como vigente si es posterior al último éxito.</summary>
    public static bool HasActiveFailure(PlanificacionSyncStatusDto sync) =>
        !string.IsNullOrWhiteSpace(sync.LastFailure)
        && sync.LastFailureAtUtc is { } failed
        && (sync.LastSuccessAtUtc is null || failed > sync.LastSuccessAtUtc);

    public static string StatusCss(PlanificacionSyncStatusDto sync) =>
        sync.IsRunning
            ? "is-running"
            : sync.LastFailureAtUtc is { } failed && (sync.LastSuccessAtUtc is null || failed > sync.LastSuccessAtUtc)
                ? "is-error"
                : sync.LastSuccessAtUtc is null ? "is-pending" : "is-ok";

    private static DateTime ToLima(DateTime utc)
    {
        var value = utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeFromUtc(value, Lima);
    }

    private static TimeZoneInfo ResolveLima()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Lima"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("SA Pacific Standard Time"); }
        catch (InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }
}
