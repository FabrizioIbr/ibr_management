using Ibr.Web.Components.Ibri.Mascot;

namespace Ibr.Web.Components.Ibri.Tutorials;

/// <summary>Guías paso a paso de Ibri para el Portal de Vacaciones.</summary>
public static class IbriVacationTutorials
{
    public const string Rest = "vacations.rest-tutorial";
    public const string Planning = "vacations.planner-tutorial";
    public const string Send = "vacations.send-tutorial";
    public const string Conciliation = "vacations.conciliation-tutorial";

    private static readonly IReadOnlyDictionary<string, IbriTutorialDefinition> Catalog =
        new Dictionary<string, IbriTutorialDefinition>(StringComparer.OrdinalIgnoreCase)
        {
            [Rest] = RestTutorial(), [Planning] = PlanningTutorial(),
            [Send] = SendTutorial(), [Conciliation] = ConciliationTutorial()
        };

    public static IbriTutorialDefinition? Find(string? id) =>
        id is not null && Catalog.TryGetValue(id, out var definition) ? definition : null;

    private static IbriTutorialDefinition RestTutorial() => new(
        Rest,
        "¿Cómo organizamos tus descansos vacacionales?",
        "Veamos cómo se distribuyen tus días y qué alternativas permite tu período.",
        "beach_access",
        [
            new("¿Cómo se reparten los días?",
                "Algunos períodos siguen la distribución 7-8-15: un descanso continuo de 7 días, otro de 8 y 15 días flexibles. No todos los períodos usan esta regla; los derechos flexibles heredados o personalizados pueden tener otra distribución.",
                "calendar_view_week",
                Visual: new(IbriTutorialVisualKind.DayBlocks,
                    [new("Descanso continuo", 7, "brand", "7 días"), new("Descanso continuo", 8, "accent", "8 días"), new("Días flexibles", 15, "soft")],
                    "Distribución 7-8-15, solo cuando corresponde"),
                Example: "7 + 8 + 15 = 30 días."),
            new("¿Qué quiere decir descanso completo?",
                "Cuando aplica 7-8-15, los bloques de 7 y 8 días se toman seguidos. Cada descanso queda registrado por separado.",
                "view_week",
                Visual: new(IbriTutorialVisualKind.Sequence,
                    [new("Primer bloque", 7, "brand", "Días seguidos"), new("Segundo bloque", 8, "accent", "Días seguidos")],
                    "Cada bloque continuo es un descanso independiente"),
                Example: "Por ejemplo, puedes tomar primero 7 días seguidos y en otra fecha los 8 restantes."),
            new("¿Puedo repartir los días flexibles?",
                "Sí. Puedes distribuirlos en descansos más cortos. Cada descanso que registres se convierte en una planificación independiente.",
                "splitscreen",
                Visual: new(IbriTutorialVisualKind.FlexibleSplit,
                    [new("Primer descanso", 4, "soft"), new("Segundo descanso", 3, "soft"), new("Quedan", 8, "brand")],
                    "Ejemplo de distribución de 15 días flexibles"),
                Example: "4 días ahora, 3 después y 8 más adelante."),
            new("¿Qué opciones tengo para tomar 10 días?",
                "El portal puede mostrar distintas distribuciones. Revisemos las alternativas que realmente permite tu período, tus fechas y tu saldo.",
                "alt_route", Mascot: IbriMascotState.Thinking,
                Visual: new(IbriTutorialVisualKind.Alternatives,
                    [new("10 días", 10, "soft", "Flexibles"), new("7 + 3 días", 10, "brand", "7 continuos + 3 flexibles"), new("8 + 2 días", 10, "accent", "8 continuos + 2 flexibles")],
                    "Opciones ilustrativas; el portal valida las disponibles"),
                Example: "Son opciones ilustrativas. La distribución 7-8-15 no aplica necesariamente a todos los períodos.")
        ]);

    private static IbriTutorialDefinition PlanningTutorial() => new(
        Planning,
        "¿Cómo organizamos las vacaciones del equipo?",
        "Te acompaño a revisar a quién ayudaremos, qué período corresponde y qué fechas podemos proponer.",
        "event_note",
        [
            new("Empecemos por tu equipo",
                "Elige a la persona a quien quieres ayudar a organizar sus vacaciones. Si no la encuentras, revisa que estés en el equipo que tienes asignado.",
                "person_search", Mascot: IbriMascotState.Speaking),
            new("¿Qué período vamos a revisar?",
                "Cada período agrupa días ganados y tiene su propia fecha límite. El selector te muestra los períodos disponibles para esta persona.",
                "event", Visual: new(IbriTutorialVisualKind.Chips,
                    [new("Anterior", Tone: "warn"), new("Actual", Tone: "brand"), new("En formación", Tone: "soft")],
                    "Elige el período que quieras organizar"),
                TargetElementId: "ibri-ps-period", HighlightLabel: "Selector de período"),
            new("¿Cuántos días quedan por organizar?",
                "Miremos el saldo, lo que ya está planificado y lo que falta cubrir. Así tendremos una idea clara antes de elegir fechas.",
                "insights", Visual: new(IbriTutorialVisualKind.IndicatorGrid,
                    [new("Saldo del período", Tone: "brand"), new("Planificados", Tone: "accent"), new("Solicitudes Buk", Tone: "soft"), new("Pendientes de cubrir", Tone: "warn")],
                    "Cada cifra responde a una pregunta distinta"),
                TargetElementId: "ibri-ps-indicators", HighlightLabel: "Indicadores del período"),
            new("¿En qué mes lo organizamos?",
                "El calendario muestra los meses relacionados con el período. Elige uno para revisar las fechas posibles.",
                "calendar_month", TargetElementId: "ibri-ps-months", HighlightLabel: "Meses disponibles"),
            new("Elijamos las fechas",
                "Selecciona el inicio y el fin del descanso. El portal comprueba la duración frente al saldo y los límites de este período.",
                "date_range", TargetElementId: "ibri-ps-panel", HighlightLabel: "Fechas del descanso"),
            new("¿Cómo repartimos los días?",
                "Si este período permite fraccionar el descanso, podrás elegir una distribución válida. Si registras varios descansos, cada uno tendrá su propia planificación.",
                "splitscreen", Mascot: IbriMascotState.Thinking,
                TargetElementId: "ibri-ps-panel", HighlightLabel: "Distribución del descanso"),
            new("Guardemos el plan",
                "Al guardar, las fechas quedan registradas en el planificador. Después podemos comunicarlas al colaborador; guardar no crea por sí solo una solicitud en Buk.",
                "save", Mascot: IbriMascotState.Success,
                TargetElementId: "ibri-ps-panel", HighlightLabel: "Guardar planificación"),
            new("¿Por qué quizá no puedo avanzar a otro período?",
                "Puede que haya días próximos a vencer que debamos atender primero. Esto depende de la prioridad, la política y las reglas vigentes. Cuando el portal permita avanzar, podremos revisar otros derechos elegibles.",
                "low_priority", Visual: new(IbriTutorialVisualKind.PriorityOrder,
                    [new("Días vencidos elegibles", Tone: "warn", Note: "Según la política"), new("Días próximos a vencer", Tone: "accent", Note: "Si corresponde"), new("Otros días elegibles", Tone: "brand", Note: "Después")],
                    "El orden y las restricciones dependen de las reglas vigentes")),
            new("¿Qué pasa si tomamos días antes de consolidarlos?",
                "Un descanso antes de consolidar un derecho puede ser un adelanto si las reglas lo permiten. Los días proyectados no son automáticamente disponibilidad: revisemos lo que el portal valida para este caso.",
                "timeline", Mascot: IbriMascotState.Analyzing,
                Visual: new(IbriTutorialVisualKind.Timeline,
                    [new("Hoy", Tone: "soft"), new("Se consolida el derecho", Tone: "accent"), new("Empieza el descanso", Tone: "brand")],
                    "Las fechas ayudan a entender cuándo se genera y cuándo se usa el derecho"))
        ]);

    private static IbriTutorialDefinition SendTutorial() => new(
        Send,
        "¿Cómo compartimos la planificación?",
        "Primero dejamos el plan listo, luego comunicamos las fechas y el colaborador registra su solicitud en Buk.",
        "forward_to_inbox",
        [
            new("Sigamos el recorrido",
                "Una vez acordadas las fechas, las registramos en el planificador. Luego las comunicamos para que el colaborador presente su solicitud en Buk.",
                "route", Visual: new(IbriTutorialVisualKind.Flow,
                    [new("Acordar fechas", Tone: "soft"), new("Planificar", Tone: "brand"), new("Comunicar", Tone: "accent"), new("Solicitar en Buk", Tone: "warn")],
                    "El plan local y la solicitud en Buk son pasos distintos"),
                TargetElementId: "ibri-envio-root", HighlightLabel: "Envío de planificación"),
            new("¿Qué descansos falta comunicar?",
                "En esta pestaña revisamos los descansos pendientes y el estado de su comunicación.",
                "mark_email_unread", TargetElementId: "ibri-envio-root", HighlightLabel: "Descansos pendientes"),
            new("Revisemos antes de enviar",
                "Abre la vista previa para confirmar que las fechas acordadas estén correctas. Al confirmar, el portal envía el correo al colaborador.",
                "preview", TargetElementId: "ibri-envio-root", HighlightLabel: "Vista previa"),
            new("¿Para qué sirve la exportación?",
                "Puedes usar la exportación junto con la comunicación. Cada descanso conserva su propio registro.",
                "download", Mascot: IbriMascotState.Success,
                TargetElementId: "ibri-envio-root", HighlightLabel: "Exportación y registros"),
            new("¿Qué hace Ibri en este paso?",
                "Yo te acompaño a revisar el recorrido. Tú confirmas el correo desde el portal y el colaborador registra su solicitud en Buk.",
                "info", Mascot: IbriMascotState.Speaking)
        ]);

    private static IbriTutorialDefinition ConciliationTutorial() => new(
        Conciliation,
        "¿Cómo comparamos el plan con Buk?",
        "Veamos si las fechas acordadas coinciden con las de la solicitud registrada en Buk.",
        "rule",
        [
            new("¿Qué revisa la conciliación?",
                "Compara la planificación del portal con la solicitud que aparece en Buk. Nos ayuda a detectar diferencias; no cambia el estado oficial de Buk.",
                "compare_arrows", TargetElementId: "ibri-conciliacion-root", HighlightLabel: "Conciliación"),
            new("Cuando las fechas coinciden",
                "Si ambos registros muestran las mismas fechas, la conciliación indica que coinciden.",
                "check_circle", Mascot: IbriMascotState.Success,
                Visual: new(IbriTutorialVisualKind.Comparison,
                    [new("Plan: 18 al 25 de diciembre", Tone: "brand"), new("Buk: 18 al 25 de diciembre", Tone: "accent"), new("Fechas coincidentes", Tone: "ok")],
                    "Ejemplo ilustrativo"),
                TargetElementId: "ibri-conciliacion-root", HighlightLabel: "Coincidencia"),
            new("Cuando encontramos fechas distintas",
                "Si las fechas no coinciden, revisemos los dos registros para entender qué cambió.",
                "error_outline", Mascot: IbriMascotState.Analyzing,
                Visual: new(IbriTutorialVisualKind.Comparison,
                    [new("Plan: 18 al 25 de diciembre", Tone: "brand"), new("Buk: 20 al 27 de diciembre", Tone: "warn"), new("Requiere revisión", Tone: "warn")],
                    "Ejemplo ilustrativo"),
                TargetElementId: "ibri-conciliacion-root", HighlightLabel: "Diferencia"),
            new("¿Cómo revisamos una diferencia?",
                "Puede deberse a un cambio de fechas, a otra solicitud o a descansos registrados por separado. Revisemos los registros relacionados para decidir qué corresponde.",
                "fact_check", TargetElementId: "ibri-conciliacion-root", HighlightLabel: "Revisión"),
            new("¿La conciliación cambia Buk?",
                "No. Las decisiones que tomamos aquí dejan evidencia en el portal, pero no modifican la solicitud oficial en Buk.",
                "shield", Mascot: IbriMascotState.Speaking)
        ]);
}
