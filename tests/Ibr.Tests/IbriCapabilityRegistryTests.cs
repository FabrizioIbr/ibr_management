using Ibr.Application.Auth;
using Ibr.Application.Ibri.Capabilities;
using Ibr.Application.Ibri.Context;
using Ibr.Application.Ibri.Contracts;
using Ibr.Application.Portals;
using Ibr.Web.Components.Ibri.Modules.Vacations;

namespace Ibr.Tests;

public sealed class IbriCapabilityRegistryTests
{
    private static IbriContext Context(
        string? portalCode,
        IReadOnlyList<string>? roles = null,
        int? selectedEmployeeId = null) =>
        new("/portal/1", portalCode, portalCode, 10, 20, "Usuario Prueba", roles ?? [], false, selectedEmployeeId);

    [Fact]
    public void Capacidades_de_vacaciones_solo_aplican_a_su_portal()
    {
        var registry = new IbriCapabilityRegistry();
        registry.Register(new IbriVacationsModule());

        Assert.Equal(9, registry.ForContext(Context(PortalCodes.ControlVacaciones)).Count);
        Assert.Empty(registry.ForContext(Context(PortalCodes.Remuneraciones)));
        Assert.Empty(registry.ForContext(Context(null)));
    }

    [Fact]
    public void Las_capacidades_operativas_tienen_componente_y_categoria()
    {
        var registry = new IbriCapabilityRegistry();
        registry.Register(new IbriVacationsModule());

        var capabilities = registry.ForContext(Context(PortalCodes.ControlVacaciones));

        Assert.All(capabilities, capability =>
        {
            Assert.True(capability.IsAvailable);
            Assert.NotNull(capability.Component);
            Assert.False(string.IsNullOrWhiteSpace(capability.Group));
        });
        Assert.Contains(capabilities, capability => capability.Group == IbriCapabilityGroups.Learn);
        Assert.Contains(capabilities, capability => capability.Group == IbriCapabilityGroups.Answers);
        Assert.Equal(2, capabilities.Select(capability => capability.Group).Distinct().Count());
        Assert.All(capabilities, capability =>
            Assert.Contains(capability.Group, new[] { IbriCapabilityGroups.Learn, IbriCapabilityGroups.Answers }));
        Assert.Equal(4, capabilities.Count(capability => capability.Kind == IbriCapabilityKind.Tutorial));
        Assert.Equal(5, capabilities.Count(capability => capability.Kind == IbriCapabilityKind.Guide));
        Assert.DoesNotContain(capabilities, capability => capability.Group == IbriCapabilityGroups.PlanningAdvisor);
        Assert.DoesNotContain(capabilities, capability => capability.Kind == IbriCapabilityKind.Tool);
        Assert.DoesNotContain(capabilities, capability =>
            HasMpavMarker(capability.Id) || HasMpavMarker(capability.Name) || HasMpavMarker(capability.Description));
        Assert.DoesNotContain(capabilities, capability => capability.Name.Contains("Asesor de planificación", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void El_asesor_y_las_capacidades_mpav_retiradas_no_estan_en_el_catalogo_activo()
    {
        var registry = new IbriCapabilityRegistry();
        registry.Register(new IbriVacationsModule());

        var approver = registry.ForContext(Context(PortalCodes.ControlVacaciones, ["RRHH"]));
        var admin = registry.ForContext(Context(PortalCodes.ControlVacaciones, ["System_Admin", "RRHH"]));

        Assert.DoesNotContain(approver, capability => capability.Id == "vacations.mpav-advisor");
        Assert.DoesNotContain(admin, capability => capability.Id == "vacations.mpav-advisor");
        Assert.DoesNotContain(approver, capability =>
            HasMpavMarker(capability.Id) || HasMpavMarker(capability.Name) || HasMpavMarker(capability.Description));
        Assert.DoesNotContain(admin, capability =>
            HasMpavMarker(capability.Id) || HasMpavMarker(capability.Name) || HasMpavMarker(capability.Description));
    }

    [Fact]
    public void Los_grupos_se_ordenan_para_la_navegacion_interna()
    {
        Assert.True(IbriCapabilityGroups.OrderOf(IbriCapabilityGroups.Learn)
            < IbriCapabilityGroups.OrderOf(IbriCapabilityGroups.Answers));
    }

    [Fact]
    public void Una_capacidad_que_exige_colaborador_solo_aparece_con_contexto_seleccionado()
    {
        var registry = new IbriCapabilityRegistry();
        registry.Register(new TestModule(
        [
            new IbriCapability(
                "test.employee",
                null,
                "Herramienta por colaborador",
                "Prueba.",
                "person",
                IbriCapabilityKind.Tool,
                [],
                RequiresSelectedEmployee: true)
        ]));

        Assert.Empty(registry.ForContext(Context(null)));
        Assert.Single(registry.ForContext(Context(null, selectedEmployeeId: 20)));
    }

    [Fact]
    public void Un_modulo_futuro_se_registra_sin_cambiar_el_nucleo()
    {
        var registry = new IbriCapabilityRegistry();
        registry.Register(new TestModule(
        [
            new IbriCapability(
                "future.guide",
                "ceses-liquidaciones",
                "Guia futura",
                "Prueba de extension.",
                "lightbulb",
                IbriCapabilityKind.Guide,
                [])
        ]));

        Assert.Single(registry.ForContext(Context("ceses-liquidaciones")));
        Assert.Empty(registry.ForContext(Context(PortalCodes.ControlVacaciones)));
        Assert.NotNull(registry.Find("future.guide"));
    }

    [Fact]
    public void El_contexto_toma_la_identidad_efectiva_y_normaliza_la_ruta()
    {
        var portal = new PortalDto(
            7, "Control de Vacaciones", PortalCodes.ControlVacaciones, null, "#0014FF",
            "beach_access", PortalStatus.Available, true, false, true, []);
        var user = new EffectiveUserContext(
            12, 34, "Ana Perez", ["RRHH"], null, true);

        var context = IbriContextFactory.Create("/portal/7?tab=plan", portal, user, 99);

        Assert.Equal("/portal/7", context.Route);
        Assert.Equal(PortalCodes.ControlVacaciones, context.PortalCode);
        Assert.Equal("Control de Vacaciones", context.PortalName);
        Assert.Equal(12, context.UserId);
        Assert.Equal(34, context.EmployeeId);
        Assert.Equal("Ana Perez", context.DisplayName);
        Assert.True(context.IsImpersonating);
        Assert.Equal(99, context.SelectedEmployeeId);
    }

    private sealed class TestModule(IReadOnlyList<IbriCapability> capabilities) : IIbriModule
    {
        public string Code => "test";

        public IReadOnlyList<IbriCapability> Capabilities { get; } = capabilities;
    }

    private static bool HasMpavMarker(string value) =>
        value.Contains("mpav", StringComparison.OrdinalIgnoreCase);
}
