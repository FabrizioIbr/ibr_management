using Ibr.Application.Ibri.Capabilities;
using Ibr.Application.Ibri.Contracts;
using Ibr.Web.Components.Ibri.Tutorials;

namespace Ibr.Web.Components.Ibri.Modules.Demo;

/// <summary>Capacidades aisladas para validar el nucleo de Ibri. Solo se registra en desarrollo.</summary>
public sealed class IbriDemoModule : IIbriModule
{
    public string Code => IbriModuleCodes.Demo;

    public IReadOnlyList<IbriCapability> Capabilities { get; } =
    [
        new(
            "demo.tutorial",
            null,
            "Tutorial de demostración",
            "Recorre el flujo guiado del asistente paso a paso.",
            "menu_book",
            IbriCapabilityKind.Tutorial,
            [],
            Component: typeof(IbriTutorialPlaceholder)),
        new(
            "demo.mascot",
            null,
            "Estados de la mascota",
            "Revisa las ocho expresiones y sus animaciones.",
            "face",
            IbriCapabilityKind.Tool,
            [],
            Component: typeof(IbriMascotStateBoard)),
        new(
            "demo.guide",
            null,
            "Guía de conocimiento",
            "Ejemplo del formato de guía sin datos reales.",
            "lightbulb",
            IbriCapabilityKind.Guide,
            [])
    ];
}
