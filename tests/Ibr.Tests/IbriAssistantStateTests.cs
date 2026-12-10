using Ibr.Application.Ibri.Contracts;
using Ibr.Web.Components.Ibri.Core;
using Ibr.Web.Components.Ibri.Mascot;

namespace Ibr.Tests;

public sealed class IbriAssistantStateTests
{
    private static IbriCapability Capability(IbriCapabilityKind kind) =>
        new("test", null, "Prueba", "Prueba", "science", kind, []);

    [Fact]
    public void Abrir_y_cerrar_restablecen_el_estado_visual()
    {
        var state = new IbriAssistantState();

        state.Open();

        Assert.True(state.IsOpen);
        Assert.False(state.IsMinimized);
        Assert.Equal(IbriAssistantView.Menu, state.View);
        Assert.Equal(IbriMascotState.Happy, state.Mascot);

        state.Close();

        Assert.False(state.IsOpen);
        Assert.Equal(IbriMascotState.Idle, state.Mascot);
        Assert.Null(state.ActiveCapabilityId);
    }

    [Fact]
    public void Minimizar_y_restaurar_conservan_la_capacidad_activa()
    {
        var state = new IbriAssistantState();
        state.Open();
        state.OpenCapability(Capability(IbriCapabilityKind.Tutorial));

        state.Minimize();
        Assert.True(state.IsMinimized);
        Assert.Equal(IbriAssistantView.Capability, state.View);

        state.Restore();
        Assert.False(state.IsMinimized);
        Assert.Equal(IbriAssistantView.Capability, state.View);
    }

    [Fact]
    public void Cada_tipo_de_capacidad_cambia_la_expresion_de_la_mascota()
    {
        var state = new IbriAssistantState();
        state.Open();

        state.OpenCapability(Capability(IbriCapabilityKind.Tutorial));
        Assert.Equal(IbriMascotState.Guiding, state.Mascot);

        state.OpenCapability(Capability(IbriCapabilityKind.Guide));
        Assert.Equal(IbriMascotState.Speaking, state.Mascot);

        state.OpenCapability(Capability(IbriCapabilityKind.Tool));
        Assert.Equal(IbriMascotState.Thinking, state.Mascot);
    }

    [Fact]
    public void La_categoria_agrupa_y_permite_volver_al_menu()
    {
        var state = new IbriAssistantState();
        state.Open();

        state.ShowGroup(IbriCapabilityGroups.Learn);
        Assert.Equal(IbriAssistantView.Group, state.View);
        Assert.Equal(IbriCapabilityGroups.Learn, state.SelectedGroup);

        state.OpenCapability(Capability(IbriCapabilityKind.Guide));
        state.BackToGroup();
        Assert.Equal(IbriAssistantView.Group, state.View);
        Assert.Equal(IbriCapabilityGroups.Learn, state.SelectedGroup);

        state.ShowMenu();
        Assert.Equal(IbriAssistantView.Menu, state.View);
        Assert.Null(state.SelectedGroup);
    }

    [Fact]
    public void La_navegacion_vuelve_al_menu_sin_cerrar_el_asistente()
    {
        var state = new IbriAssistantState();
        state.Open();
        state.OpenCapability(Capability(IbriCapabilityKind.Guide));

        state.OnRouteChanged();

        Assert.True(state.IsOpen);
        Assert.Equal(IbriAssistantView.Menu, state.View);
        Assert.Null(state.ActiveCapabilityId);
        Assert.Equal(IbriMascotState.Idle, state.Mascot);
    }
}
