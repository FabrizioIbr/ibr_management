using Ibr.Application.Integrations;
using Ibr.Domain.Entities;

namespace Ibr.Web.Components.Portals.GestionMaestros;

/// <summary>Traducciones y formatos del centro de procesos y orquestación.</summary>
internal static class AutomationFlowUi
{
    public static (string Label, string Tone, string Icon) StepStatus(string? status) => status switch
    {
        "Disabled" => ("Deshabilitado", "muted", "block"),
        IntegrationFlowStepRunStatus.Success => ("Correcto", "success", "check_circle"),
        IntegrationFlowStepRunStatus.PartialSuccess => ("Parcial", "warning", "warning"),
        IntegrationFlowStepRunStatus.Failed => ("Fallido", "danger", "error"),
        IntegrationFlowStepRunStatus.TimedOut => ("Timeout", "danger", "timer_off"),
        IntegrationFlowStepRunStatus.Skipped => ("Omitido", "muted", "skip_next"),
        IntegrationFlowStepRunStatus.Running => ("En ejecución", "info", "sync"),
        IntegrationFlowStepRunStatus.Retrying => ("Reintentando", "warning", "replay"),
        IntegrationFlowStepRunStatus.Pending => ("Pendiente", "muted", "schedule"),
        _ => ("Pendiente", "muted", "schedule")
    };

    public static (string Label, string Tone) RunStatus(string? status) => status switch
    {
        IntegrationFlowRunStatus.Success => ("Correcta", "success"),
        IntegrationFlowRunStatus.PartialSuccess => ("Parcial", "warning"),
        IntegrationFlowRunStatus.Failed => ("Fallida", "danger"),
        IntegrationFlowRunStatus.Aborted => ("Detenida", "danger"),
        IntegrationFlowRunStatus.Running => ("En ejecución", "info"),
        _ => ("Sin ejecuciones", "muted")
    };

    public static string Trigger(string? trigger) => trigger switch
    {
        IntegrationTrigger.Manual => "Manual",
        IntegrationTrigger.Cron => "Automática",
        IntegrationTrigger.Flow => "Flujo",
        _ => trigger ?? "—"
    };

    public static string Duration(long? milliseconds)
    {
        if (milliseconds is null or < 0) return "—";
        var span = TimeSpan.FromMilliseconds(milliseconds.Value);
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours} h {span.Minutes} min";
        if (span.TotalMinutes >= 1) return $"{span.Minutes} min {span.Seconds} s";
        return $"{Math.Max(1, span.Seconds)} s";
    }

    public static string Duration(DateTime? start, DateTime? end) =>
        start is null || end is null ? "—" : Duration((long?)(end.Value - start.Value).TotalMilliseconds);

    public static string Condition(string? condition) => condition switch
    {
        IntegrationFlowContinuationCondition.SuccessOrPartialSuccess => "Continuar con correcto o parcial",
        IntegrationFlowContinuationCondition.Always => "Continuar siempre",
        _ => "Continuar solo si es correcto"
    };

    public static string FailurePolicy(string? policy) =>
        string.Equals(policy, IntegrationFlowFailurePolicy.Continue, StringComparison.Ordinal)
            ? "Continuar con los pasos independientes"
            : "Detener el flujo ante un fallo";

    public static string RecoveryPolicy(string? policy) =>
        string.Equals(policy, IntegrationRecoveryPolicy.None, StringComparison.Ordinal)
            ? "No recuperar ocurrencias atrasadas"
            : "Recuperar la última ocurrencia atrasada";

    public static string StepOrigin(bool hasDependency, int? dependsOnStepOrder) =>
        hasDependency ? $"Depende del paso {dependsOnStepOrder}" : "Paso inicial";

    public static string ProcessDescription(AutomationProcessDto process, AutomationProcessCatalog.ProcessInfo info)
    {
        // Employees cambió de comportamiento: el texto curado tiene prioridad sobre el valor
        // persistido antes de la corrección de detección de ceses.
        if (string.Equals(process.Code, "employees", StringComparison.OrdinalIgnoreCase))
        {
            return info.Description;
        }

        // El texto curado de Indicadores refleja el modelo V2 y evita arrastrar una descripción
        // persistida más extensa que rompe la consistencia visual de las cards.
        if (string.Equals(process.Code, "indicators-snapshot", StringComparison.OrdinalIgnoreCase))
        {
            return info.Description;
        }

        return string.IsNullOrWhiteSpace(process.Description) ? info.Description : process.Description!;
    }

    public static string NextRunLabel(DateTime? nextRunUtc) =>
        nextRunUtc is null ? "Sin programación" : AutomationUi.LimaTime(nextRunUtc);

    public static string Frequency(string? cron) =>
        string.IsNullOrWhiteSpace(cron) ? "Solo manual" : AutomationUi.Frequency(cron);
}
