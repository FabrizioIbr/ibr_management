using Ibr.Application.Maestros;

namespace Ibr.Web.Components.Shared;

/// <summary>
/// Explica en español qué hará la ejecución manual de un proceso antes de confirmarla.
/// Los nombres de tablas y clases quedan como detalle técnico, nunca como explicación principal.
/// La vista nueva de /admin/endpoints usa <c>AutomationProcessCatalog</c>; este texto se conserva
/// para el catálogo genérico y como respaldo.
/// </summary>
internal static class IntegrationRunInfo
{
    /// <summary>La página solo ofrece la acción en catálogos que la declaran (RowActionText).</summary>
    public static bool Supports(CatalogSchema schema) => schema.RowActionText is not null;

    public static string Describe(CatalogRow row)
    {
        var code = row[CatalogSchema.TitleKey]?.ToString()?.Trim();
        var path = row.TryGetValue("Path", out var value) ? value?.ToString() : null;

        return code?.ToLowerInvariant() switch
        {
            "employees" =>
                "Sincronizará desde Buk las áreas, cargos y colaboradores de la empresa, y creará o actualizará los accesos nuevos. " +
                "También aplicará los ceses que Buk confirme.",
            "vacations" =>
                "Refrescará desde Buk las truncas, los saldos, los periodos y las solicitudes de vacaciones de la nómina activa. " +
                "No envía correos.",
            "companies" =>
                "Actualizará el catálogo de empresas vigentes de Buk.",
            "vacation-definitions" =>
                "Sincronizará el catálogo de tipos y reglas de vacaciones de Buk.",
            "vacation-employee" =>
                "Actualizará únicamente al colaborador indicado en las opciones avanzadas (employeeId), " +
                "incluyendo su historial de vacaciones, solicitudes y saldo.",
            "indicators-snapshot" =>
                "Tomará la fotografía mensual de indicadores de vacaciones que alimenta el tablero y las alertas.",
            "vacation-alerts-generate" =>
                "Generará el informe del día 15 con riesgo crítico, alto y regularización desde el Ledger V2 y dejará las notificaciones en cola. No envía correos.",
            "vacation-alerts-send" =>
                "Despachará los correos de las alertas pendientes que sigan vigentes. Requiere autorización y confirmación.",
            "ceses-autosync" =>
                "Revisará los expedientes de cese activos y actualizará el estado de sus activos y solicitudes.",
            _ =>
                $"Ejecutará el proceso «{code}» contra el sistema configurado. " +
                "El resultado y los conteos quedarán en el historial de ejecuciones."
        };
    }
}
