namespace Ibr.Application.Vacations.Alerts;

/// <summary>
/// Calendario funcional de las alertas vacacionales. Es la única fuente de las fechas de
/// comunicación y de los plazos de planificación/registro; no se duplican reglas en jobs ni UI.
/// <para>
/// Regla general: informe el día 15, planificación el día 25 y registro en Buk el día 30.
/// Febrero se adelanta: planificación el día 23 y registro el día 28. La zona horaria de negocio
/// es <c>America/Lima</c>; el cálculo de la fecha efectiva lo hace <c>clock.PeruToday()</c>.
/// </para>
/// </summary>
public static class VacationAlertCalendar
{
    public const string TimeZoneId = "America/Lima";

    public const int DiaInforme = 15;
    public const int DiaLimitePlanificacion = 25;
    public const int DiaLimiteRegistroBuk = 30;
    public const int DiaLimitePlanificacionFebrero = 23;
    public const int DiaLimiteRegistroBukFebrero = 28;

    /// <summary>Primer día del mes de reporte al que pertenece la fecha.</summary>
    public static DateOnly PeriodoDe(DateOnly date) => new(date.Year, date.Month, 1);

    public static DateOnly FechaInforme(DateOnly periodo) =>
        new(periodo.Year, periodo.Month, DiaInforme);

    public static DateOnly FechaInforme(int year, int month) =>
        FechaInforme(new DateOnly(year, month, 1));

    public static DateOnly FechaLimitePlanificacion(DateOnly periodo) =>
        new(periodo.Year, periodo.Month, periodo.Month == 2 ? DiaLimitePlanificacionFebrero : DiaLimitePlanificacion);

    public static DateOnly FechaLimitePlanificacion(int year, int month) =>
        FechaLimitePlanificacion(new DateOnly(year, month, 1));

    public static DateOnly FechaLimiteRegistroBuk(DateOnly periodo) =>
        new(periodo.Year, periodo.Month, periodo.Month == 2 ? DiaLimiteRegistroBukFebrero : DiaLimiteRegistroBuk);

    public static DateOnly FechaLimiteRegistroBuk(int year, int month) =>
        FechaLimiteRegistroBuk(new DateOnly(year, month, 1));

    /// <summary>True cuando la fecha es el día de emisión del informe inicial.</summary>
    public static bool EsFechaInforme(DateOnly date) => date.Day == DiaInforme;

    /// <summary>Próxima fecha de informe (hoy si es día 15; si no, el 15 del mes siguiente).</summary>
    public static DateOnly ProximoInforme(DateOnly from)
    {
        var current = FechaInforme(PeriodoDe(from));
        return from <= current ? current : FechaInforme(PeriodoDe(from).AddMonths(1));
    }
}
