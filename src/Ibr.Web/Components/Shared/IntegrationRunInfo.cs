using Ibr.Application.Maestros;

namespace Ibr.Web.Components.Shared;

/// <summary>
/// Explica en español qué hará la ejecución manual de un endpoint, antes de confirmarla.
/// Usa solo datos del propio registro (código y ruta); los códigos conocidos de Buk tienen
/// un detalle más preciso y el resto cae a una descripción genérica.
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
                "Traerá desde Buk las áreas, cargos y empleados de la empresa y creará/actualizará también los usuarios nuevos. " +
                "Se escriben: Areas, Cargos, Cargos_Areas, Empleados y Usuarios.",
            "vacations" =>
                "Recorrerá los EMPLEADOS ACTIVOS que reporte Buk (employees/active) y para cada uno refrescará: " +
                "en earned_vacations → Vacaciones_ApiBuk SOLO las truncas actuales y las compras sin vencer (optimización del cron) " +
                "y con ellas actualizará Truncas/Compensadas y el Saldo recalculado en Vacaciones_LedgerFinal; " +
                "saldo vacations_available → Empleados.SaldoActualBuk, " +
                "más las solicitudes globales vacations/requested (TODOS los estados) → Solicitudes_Vacaciones. También sincroniza el catálogo " +
                "vacation_definitions → Vacaciones_Definitions.",
            "companies" =>
                "Actualizará la tabla Companies con las empresas vigentes de Buk.",
            "vacation-definitions" =>
                "Sincronizará el catálogo de definiciones de vacaciones (vacation_definitions → Vacaciones_Definitions): " +
                "sirve para interpretar en la UI por qué un periodo no tiene fecha de vencimiento.",
            "vacation-employee" =>
                "Actualizará SOLO el colaborador indicado en «Opciones del endpoint (JSON)» (employeeId): " +
                "trae TODO el historial de earned_vacations (sin la optimización del cron), sus solicitudes, " +
                "su saldo (vacations_available) y refresca Truncas/Compensadas/Saldo en Vacaciones_LedgerFinal.",
            _ =>
                $"Ejecutará el job asociado a este endpoint (ruta «{(string.IsNullOrWhiteSpace(path) ? code : path)}») " +
                "contra el proveedor configurado y guardará el resultado en la bitácora de ejecuciones (IntegrationRuns)."
        };
    }
}
