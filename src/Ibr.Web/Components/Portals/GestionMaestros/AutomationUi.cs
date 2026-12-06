using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Domain.Entities;

namespace Ibr.Web.Components.Portals.GestionMaestros;

/// <summary>Traducciones y formatos del centro de automatizaciones.</summary>
internal static class AutomationUi
{
    public sealed record CategoryOption(string Value, string Label);

    public static IReadOnlyList<CategoryOption> CategoryOptions { get; } =
    [
        new(IntegrationEndpointCategory.ExternalIntegration, "Integraciones externas"),
        new(IntegrationEndpointCategory.InternalProcess, "Procesos internos"),
        new(IntegrationEndpointCategory.AutomaticCommunication, "Comunicaciones automáticas")
    ];

    public static (string Label, string Tone, string Icon) State(string state) => state switch
    {
        AutomationEffectiveState.Automatic => ("Automático", "success", "autorenew"),
        AutomationEffectiveState.Orchestrated => ("Orquestado", "info", "account_tree"),
        AutomationEffectiveState.Paused => ("Pausado", "warning", "pause_circle"),
        AutomationEffectiveState.ManualOnly => ("Solo manual", "muted", "pan_tool"),
        AutomationEffectiveState.Running => ("En ejecución", "info", "sync"),
        AutomationEffectiveState.ProcessDisabled => ("Deshabilitado", "muted", "block"),
        AutomationEffectiveState.ConnectionDisabled => ("Conexión deshabilitada", "danger", "link_off"),
        _ => ("Desconocido", "muted", "help")
    };

    public static (string Label, string Tone) RunStatus(string? status) => status switch
    {
        IntegrationRunStatus.Running => ("En ejecución", "info"),
        IntegrationRunStatus.Success => ("Correcta", "success"),
        IntegrationRunStatus.PartialSuccess => ("Éxito parcial", "warning"),
        IntegrationRunStatus.Failed => ("Fallida", "danger"),
        _ => ("Sin ejecuciones", "muted")
    };

    public static string CategoryLabel(string? category) => category switch
    {
        IntegrationEndpointCategory.ExternalIntegration => "Integraciones externas",
        IntegrationEndpointCategory.InternalProcess => "Procesos internos",
        IntegrationEndpointCategory.AutomaticCommunication => "Comunicaciones automáticas",
        _ => "Otros"
    };

    public static string CategoryIcon(string? category) => category switch
    {
        IntegrationEndpointCategory.ExternalIntegration => "cable",
        IntegrationEndpointCategory.AutomaticCommunication => "outgoing_mail",
        _ => "settings_suggest"
    };

    public static string LimaTime(DateTime? utc) =>
        utc is null ? "—" : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc), PeruTime.Zone)
            .ToString("dd/MM/yyyy HH:mm");

    public static string Frequency(string? cron) => CronServiceBridge.Describe(cron);

    private static class CronServiceBridge
    {
        public static string Describe(string? cron) => Ibr.Web.Services.CronService.Describe(cron);
    }
}
