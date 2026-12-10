using Ibr.Application.Ibri.Contracts;
using Ibr.Web.Components.Ibri.Mascot;

namespace Ibr.Web.Components.Ibri.Core;

public enum IbriAssistantView
{
    Menu = 0,
    Capability = 1,
    Group = 2
}

/// <summary>
/// Estado visual de una instancia de Ibri. Vive con el componente que lo hospeda: no consulta
/// datos de negocio y se puede probar de forma aislada en la vista de demostracion.
/// </summary>
public sealed class IbriAssistantState
{
    public bool IsOpen { get; private set; }

    public bool IsMinimized { get; private set; }

    public IbriAssistantView View { get; private set; } = IbriAssistantView.Menu;

    public string? ActiveCapabilityId { get; private set; }

    public string? SelectedGroup { get; private set; }

    public IbriMascotState Mascot { get; private set; } = IbriMascotState.Idle;

    public event Action? Changed;

    public void Open()
    {
        IsOpen = true;
        IsMinimized = false;
        View = IbriAssistantView.Menu;
        ActiveCapabilityId = null;
        SelectedGroup = null;
        Mascot = IbriMascotState.Happy;
        Notify();
    }

    public void Close()
    {
        IsOpen = false;
        IsMinimized = false;
        View = IbriAssistantView.Menu;
        ActiveCapabilityId = null;
        SelectedGroup = null;
        Mascot = IbriMascotState.Idle;
        Notify();
    }

    public void Minimize()
    {
        if (!IsOpen) return;
        IsMinimized = true;
        Notify();
    }

    public void Restore()
    {
        if (!IsOpen) return;
        IsMinimized = false;
        Notify();
    }

    public void Toggle()
    {
        if (!IsOpen)
        {
            Open();
        }
        else if (IsMinimized)
        {
            Restore();
        }
        else
        {
            Minimize();
        }
    }

    public void ShowMenu()
    {
        View = IbriAssistantView.Menu;
        ActiveCapabilityId = null;
        SelectedGroup = null;
        Mascot = IbriMascotState.Idle;
        Notify();
    }

    public void ShowGroup(string group)
    {
        View = IbriAssistantView.Group;
        ActiveCapabilityId = null;
        SelectedGroup = group;
        Mascot = IbriMascotState.Speaking;
        Notify();
    }

    public void BackToGroup()
    {
        if (SelectedGroup is null)
        {
            ShowMenu();
            return;
        }

        View = IbriAssistantView.Group;
        ActiveCapabilityId = null;
        Mascot = IbriMascotState.Speaking;
        Notify();
    }

    public void OpenCapability(IbriCapability capability)
    {
        ArgumentNullException.ThrowIfNull(capability);

        View = IbriAssistantView.Capability;
        ActiveCapabilityId = capability.Id;
        Mascot = capability.Kind switch
        {
            IbriCapabilityKind.Tutorial => IbriMascotState.Guiding,
            IbriCapabilityKind.Guide => IbriMascotState.Speaking,
            _ => IbriMascotState.Thinking
        };
        Notify();
    }

    public void SetMascot(IbriMascotState state)
    {
        Mascot = state;
        Notify();
    }

    /// <summary>La navegacion de la aplicacion vuelve al menu principal, sin cerrar el asistente.</summary>
    public void OnRouteChanged()
    {
        if (!IsOpen) return;

        View = IbriAssistantView.Menu;
        ActiveCapabilityId = null;
        SelectedGroup = null;
        Mascot = IbriMascotState.Idle;
        Notify();
    }

    private void Notify() => Changed?.Invoke();
}
