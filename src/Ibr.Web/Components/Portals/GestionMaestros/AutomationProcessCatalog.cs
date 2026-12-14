namespace Ibr.Web.Components.Portals.GestionMaestros;

/// <summary>
/// Metadatos funcionales de los procesos del motor de conexiones. La UI y los modales usan
/// lenguaje empresarial; el código técnico queda como dato secundario.
/// </summary>
internal static class AutomationProcessCatalog
{
    // Solo metadatos técnicos y de presentación que NO son editables por el administrador.
    // La categoría, el orden, el nombre y la descripción viven en IntegrationEndpoints.
    public sealed record ProcessInfo(
        string Code,
        string Name,
        string Icon,
        string Description,
        string Source,
        string Impact,
        bool GeneratesAlerts,
        bool SendsEmail,
        string? ApproxDuration);

    private static readonly Dictionary<string, ProcessInfo> ByCode = new(StringComparer.OrdinalIgnoreCase)
    {
        ["companies"] = new(
            "companies", "Empresas de Buk", "business",
            "Mantiene el catálogo de empresas vigentes que se usan en todo el portal.",
            "Buk", "Actualiza las empresas disponibles para reportes y filtros.",
            false, false, "Menos de 1 minuto"),

        ["cache-refresh"] = new(
            "cache-refresh", "Actualizar caché general", "refresh",
            "Invalida cachés funcionales locales; los datos se vuelven a cargar cuando una vista los solicita.",
            "Cachés funcionales de esta instancia", "No sincroniza ni recalcula información masivamente.",
            false, false, "Segundos"),

        ["employees"] = new(
            "employees", "Colaboradores y organización", "groups",
            "Sincroniza áreas, cargos, empleados y usuarios nuevos desde Buk. Detecta inactivos e inexistentes sin confirmar el cese ni revocar accesos; esa confirmación queda en Remuneraciones.",
            "Buk", "Actualiza la nómina, la jerarquía y los accesos. Es la base de vacaciones y remuneraciones.",
            false, false, "Entre 5 y 20 minutos según la nómina"),

        ["employees-history"] = new(
            "employees-history", "Historial de un colaborador", "history",
            "Importa los vínculos históricos de uno o varios documentos concretos.",
            "Buk", "Solo se ejecuta a mano y requiere indicar los números de documento.",
            false, false, "Segundos por documento"),

        ["vacations"] = new(
            "vacations", "Vacaciones y solicitudes Buk", "beach_access",
            "Refresca truncas, saldos, periodos y solicitudes de vacaciones desde Buk.",
            "Buk", "Actualiza los saldos y la planificación. No envía correos.",
            false, false, "Entre 10 y 45 minutos según la nómina"),

        ["vacation-definitions"] = new(
            "vacation-definitions", "Definiciones de vacaciones", "rule",
            "Sincroniza el catálogo de tipos y reglas de vacaciones de Buk.",
            "Buk", "Permite interpretar vencimientos y tipos de bolsa en la matriz.",
            false, false, "Menos de 1 minuto"),

        ["vacation-employee"] = new(
            "vacation-employee", "Vacaciones de un colaborador", "person_search",
            "Revisa el historial completo de vacaciones de un colaborador indicado en las opciones avanzadas.",
            "Buk", "Corrige un caso puntual sin recorrer toda la nómina.",
            false, false, "Menos de 1 minuto"),

        ["indicators-snapshot"] = new(
            "indicators-snapshot", "Captura de indicadores", "monitoring",
            "Actualiza el avance diario y consolida el cumplimiento vacacional mensual.",
            "Datos internos conciliados", "Alimenta los indicadores gerenciales de cumplimiento vacacional y sus consumidores operativos.",
            false, false, "Menos de 5 minutos"),

        ["vacation-alerts-generate"] = new(
            "vacation-alerts-generate", "Generación de alertas de vacaciones", "notification_add",
            "Genera el informe del día 15 con riesgo crítico, alto y regularización desde el Ledger V2 y prepara las notificaciones en cola, sin enviar correos.",
            "Ledger V2 y jerarquía interna", "Crea alertas para los aprobadores. El envío es un proceso separado.",
            true, false, "Menos de 5 minutos"),

        ["vacation-alerts-send"] = new(
            "vacation-alerts-send", "Envío de advertencias de vacaciones", "outgoing_mail",
            "Despacha los correos de las alertas pendientes que siguen vigentes.",
            "Cola de notificaciones", "Envía correos a los aprobadores. Requiere validación y autorización previa.",
            true, true, "Segundos por correo"),

        ["ceses-autosync"] = new(
            "ceses-autosync", "Sincronización de expedientes de cese", "sync",
            "Revisa los expedientes de cese activos y actualiza el estado de sus activos y solicitudes.",
            "Zoho y registros internos de cese", "Mantiene al día el seguimiento de ceses. No envía correos.",
            false, false, "Entre 1 y 10 minutos según el lote")
    };

    public static ProcessInfo For(string code, string provider)
    {
        if (ByCode.TryGetValue(code, out var info)) return info;

        return new ProcessInfo(
            code,
            code,
            "api",
            "Proceso del motor de conexiones.",
            provider,
            "Ejecuta el trabajo asociado al endpoint.",
            false,
            false,
            null);
    }
}
