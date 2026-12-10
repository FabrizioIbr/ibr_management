namespace Ibr.Application.Ibri.Contracts;

/// <summary>Tipo de funcionalidad que ofrece una capacidad de Ibri.</summary>
public enum IbriCapabilityKind
{
    Tutorial = 0,
    Guide = 1,
    Tool = 2
}

/// <summary>
/// Funcionalidad registrada por un modulo para el asistente Ibri. El contenido visual vive en
/// <see cref="Component"/> y la autorizacion se valida contra los roles del usuario efectivo.
/// </summary>
public sealed record IbriCapability(
    string Id,
    string? PortalCode,
    string Name,
    string Description,
    string Icon,
    IbriCapabilityKind Kind,
    IReadOnlyList<string> RequiredRoles,
    bool RequiresSelectedEmployee = false,
    Type? Component = null,
    bool IsAvailable = true,
    string? UnavailableReason = null,
    string Group = IbriCapabilityGroups.General)
{
    public bool AppliesTo(string? portalCode) =>
        string.IsNullOrWhiteSpace(PortalCode)
        || string.Equals(PortalCode, portalCode, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Categorias de navegacion interna que agrupan las capacidades de Ibri.</summary>
public static class IbriCapabilityGroups
{
    public const string General = "General";
    public const string Learn = "Aprende a utilizar el portal";
    public const string Answers = "Resuelve tus dudas";
    public const string PlanningAdvisor = "Asesor de planificación";

    public static readonly string[] Ordered = [Learn, Answers, General];

    public static int OrderOf(string? group) =>
        Array.FindIndex(Ordered, item => string.Equals(item, group, StringComparison.OrdinalIgnoreCase)) is var index && index >= 0
            ? index
            : Ordered.Length;
}
