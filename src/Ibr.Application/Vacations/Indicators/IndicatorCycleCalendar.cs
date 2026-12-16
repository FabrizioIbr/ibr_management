namespace Ibr.Application.Vacations.Indicators;

/// <summary>
/// Calendario único del ciclo gerencial de Indicadores V2.
/// <para>
/// Cada ciclo se identifica por el primer mes de su horizonte trimestral. La apertura oficial
/// puede generarse manualmente con la fecha efectiva de ejecución; el calendario automático
/// mantiene el cierre del ciclo anterior y la apertura del nuevo el día 5 de cada mes.
/// </para>
/// </summary>
public static class IndicatorCycleCalendar
{
    /// <summary>Primer ciclo oficial habilitado para apertura manual inmediata.</summary>
    public static readonly DateOnly PrimerCicloOficial = new(2026, 12, 1);

    /// <summary>Primer cierre regular: cierra enero-marzo y abre febrero-abril.</summary>
    public static readonly DateOnly PrimeraCapturaRegular = new(2027, 1, 5);

    public static DateOnly InicioCiclo(DateOnly date) => new(date.Year, date.Month, 1);

    public static DateOnly FinHorizonte(DateOnly inicioCiclo) =>
        inicioCiclo.AddMonths(3).AddDays(-1);

    public static DateOnly FechaApertura(DateOnly inicioCiclo) =>
        inicioCiclo.AddDays(4);

    public static DateOnly FechaCierre(DateOnly inicioCiclo) =>
        new DateOnly(FinHorizonte(inicioCiclo).Year, FinHorizonte(inicioCiclo).Month, 1)
            .AddMonths(1).AddDays(4);

    /// <summary>Ciclo cuya apertura programada corresponde al día indicado, si existe.</summary>
    public static DateOnly? CicloQueAbreEn(DateOnly date)
    {
        var sameMonth = InicioCiclo(date);
        return date.Day == 5 ? sameMonth : null;
    }

    /// <summary>Ciclo que debe cerrarse en la fecha indicada (el abierto el mes anterior).</summary>
    public static DateOnly? CicloQueCierraEn(DateOnly date)
    {
        if (date.Day != 5) return null;
        var candidate = InicioCiclo(date.AddMonths(-3));
        return date >= PrimeraCapturaRegular && FechaCierre(candidate) == date
            ? candidate : null;
    }

    public static string Etiqueta(DateOnly inicioCiclo)
    {
        var fin = inicioCiclo.AddMonths(2);
        return $"{NombreMes(inicioCiclo)} {inicioCiclo.Year}–{NombreMes(fin)} {fin.Year}";
    }

    private static string NombreMes(DateOnly date) =>
        date.Month switch
        {
            1 => "Ene", 2 => "Feb", 3 => "Mar", 4 => "Abr", 5 => "May", 6 => "Jun",
            7 => "Jul", 8 => "Ago", 9 => "Sep", 10 => "Oct", 11 => "Nov", _ => "Dic"
        };
}
