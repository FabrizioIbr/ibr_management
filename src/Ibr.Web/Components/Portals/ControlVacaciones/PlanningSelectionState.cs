namespace Ibr.Web.Components.Portals.ControlVacaciones;

/// <summary>Funciones puras para mantener duración/fechas coherentes y descartar simulaciones obsoletas.</summary>
public static class PlanningSelectionState
{
    public static DateOnly EndForDuration(DateOnly start, int days) =>
        start.AddDays(Math.Max(1, days) - 1);

    public static DateOnly EndForDuration(DateOnly start, int days, DateOnly? periodLimit, bool constrainToPeriod)
    {
        var end = EndForDuration(start, days);
        return constrainToPeriod && periodLimit is { } limit && end > limit ? limit : end;
    }

    public static int Duration(DateOnly start, DateOnly end) =>
        end < start ? 0 : end.DayNumber - start.DayNumber + 1;
}

public sealed class PlanningSimulationRequestGate
{
    private long version;

    public long Begin() => Interlocked.Increment(ref version);

    public bool IsCurrent(long requestVersion) =>
        Volatile.Read(ref version) == requestVersion;
}
