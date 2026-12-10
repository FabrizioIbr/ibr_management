using Ibr.Application.Ibri.Contracts;

namespace Ibr.Web.Components.Ibri.Chat;

public static class IbriCapabilityUi
{
    public static string KindLabel(IbriCapabilityKind kind) => kind switch
    {
        IbriCapabilityKind.Tutorial => "Tutorial",
        IbriCapabilityKind.Guide => "Guía",
        _ => "Herramienta"
    };

    public static string KindIcon(IbriCapabilityKind kind) => kind switch
    {
        IbriCapabilityKind.Tutorial => "menu_book",
        IbriCapabilityKind.Guide => "lightbulb",
        _ => "handyman"
    };

    public static string KindTone(IbriCapabilityKind kind) => kind switch
    {
        IbriCapabilityKind.Tutorial => "info",
        IbriCapabilityKind.Guide => "warning",
        _ => "brand"
    };
}
