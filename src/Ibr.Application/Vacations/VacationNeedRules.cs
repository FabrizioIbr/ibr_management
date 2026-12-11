namespace Ibr.Application.Vacations;

/// <summary>
/// Reglas compartidas de necesidad de planificación bajo política Carry.
/// <para>
/// <b>Necesidad bruta</b> = Días vencidos + Días próximos a vencer (dentro del horizonte de la vista).
/// No incluye truncas ni saldos disponibles fuera de ese horizonte.
/// </para>
/// <para>
/// <b>Por planificar</b> = Necesidad bruta − Cobertura válida (planes locales + solicitudes Buk
/// conciliadas), sin bajar de cero. Cada vista decide su horizonte, pero la fórmula es una sola.
/// </para>
/// </summary>
public static class VacationNeedRules
{
    /// <summary>Deuda histórica prioritaria: días vencidos más acumulados por convenio.</summary>
    public static decimal Overdue(decimal expiredDays, decimal accumulatedDays) =>
        Math.Max(0m, expiredDays) + Math.Max(0m, accumulatedDays);

    /// <summary>Días próximos a vencer dentro del horizonte de la vista (críticos + altos).</summary>
    public static decimal Upcoming(decimal criticalDays, decimal alertDays) =>
        Math.Max(0m, criticalDays) + Math.Max(0m, alertDays);

    /// <summary>Necesidad bruta antes de descontar coberturas válidas.</summary>
    public static decimal Gross(decimal expiredDays, decimal accumulatedDays, decimal criticalDays, decimal alertDays) =>
        Overdue(expiredDays, accumulatedDays) + Upcoming(criticalDays, alertDays);

    /// <summary>Días por planificar tras descontar la cobertura válida existente.</summary>
    public static decimal Pending(decimal grossNeed, decimal validCoverage) =>
        Math.Max(0m, grossNeed - Math.Max(0m, validCoverage));
}
