using Ibr.Application.Auth;
using Ibr.Application.Ibri.Capabilities;
using Ibr.Application.Ibri.Contracts;

namespace Ibr.Web.Components.Ibri.Modules.Vacations;

/// <summary>Capacidades informativas y educativas de Ibri para Control de Vacaciones.</summary>
public sealed class IbriVacationsModule : IIbriModule
{
    public string Code => IbriModuleCodes.Vacations;

    public IReadOnlyList<IbriCapability> Capabilities { get; } =
    [
        new("vacations.rest-tutorial", PortalCodes.ControlVacaciones,
            "\u00BFC\u00F3mo organizo mis descansos vacacionales?",
            "Te explico paso a paso c\u00F3mo se distribuyen tus d\u00EDas seg\u00FAn la pol\u00EDtica de tu per\u00EDodo.",
            "beach_access", IbriCapabilityKind.Tutorial, [], Component: typeof(IbriVacationTutorial), Group: IbriCapabilityGroups.Learn),
        new("vacations.planner-tutorial", PortalCodes.ControlVacaciones,
            "\u00BFC\u00F3mo planifico las vacaciones de mi equipo?",
            "Te acompa\u00F1o a revisar el per\u00EDodo, las fechas y los d\u00EDas disponibles.",
            "event_note", IbriCapabilityKind.Tutorial, [], Component: typeof(IbriVacationTutorial), Group: IbriCapabilityGroups.Learn),
        new("vacations.send-tutorial", PortalCodes.ControlVacaciones,
            "\u00BFC\u00F3mo comparto una planificaci\u00F3n?",
            "Revisa las fechas y comun\u00EDcalas al colaborador; luego, \u00E9l registra su solicitud en Buk.",
            "forward_to_inbox", IbriCapabilityKind.Tutorial, [], Component: typeof(IbriVacationTutorial), Group: IbriCapabilityGroups.Learn),
        new("vacations.conciliation-tutorial", PortalCodes.ControlVacaciones,
            "\u00BFC\u00F3mo verifico una solicitud de Buk?",
            "Compara las fechas acordadas con las que aparecen en Buk y revisa cualquier diferencia.",
            "rule", IbriCapabilityKind.Tutorial, [], Component: typeof(IbriVacationTutorial), Group: IbriCapabilityGroups.Learn),
        new("vacations.balances-guide", PortalCodes.ControlVacaciones,
            "\u00BFQu\u00E9 significan mis saldos vacacionales?",
            "Te ayudo a distinguir los d\u00EDas disponibles, pr\u00F3ximos a vencer, vencidos, protegidos y en formaci\u00F3n.",
            "account_balance_wallet", IbriCapabilityKind.Guide, [], Component: typeof(IbriVacationGuide), Group: IbriCapabilityGroups.Answers),
        new("vacations.indicators-guide", PortalCodes.ControlVacaciones,
            "\u00BFC\u00F3mo entiendo los indicadores y las prioridades?",
            "Te cuento qu\u00E9 muestra cada indicador y por qu\u00E9 la prioridad puede cambiar.",
            "insights", IbriCapabilityKind.Guide, [], Component: typeof(IbriVacationGuide), Group: IbriCapabilityGroups.Answers),
        new("vacations.periods-guide", PortalCodes.ControlVacaciones,
            "\u00BFQu\u00E9 son los per\u00EDodos y los adelantos?",
            "Veamos cu\u00E1ndo se generan tus d\u00EDas y qu\u00E9 significa usar un derecho antes de consolidarlo.",
            "event_available", IbriCapabilityKind.Guide, [], Component: typeof(IbriVacationGuide), Group: IbriCapabilityGroups.Answers),
        new("vacations.policies-guide", PortalCodes.ControlVacaciones,
            "\u00BFC\u00F3mo se tratan los d\u00EDas vencidos?",
            "Te explico la Prioridad de d\u00EDas vencidos y la Protecci\u00F3n de d\u00EDas vencidos seg\u00FAn la pol\u00EDtica vigente.",
            "policy", IbriCapabilityKind.Guide, [], Component: typeof(IbriVacationGuide), Group: IbriCapabilityGroups.Answers),
        new("vacations.buk-update-guide", PortalCodes.ControlVacaciones,
            "\u00BFCu\u00E1ndo se actualizan mis datos desde Buk?",
            "Consulta la \u00FAltima actualizaci\u00F3n correcta, su frecuencia y la pr\u00F3xima fecha prevista.",
            "cloud_sync", IbriCapabilityKind.Guide, [], Component: typeof(IbriVacationGuide), Group: IbriCapabilityGroups.Answers)
    ];
}
