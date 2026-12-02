namespace Ibr.Application.Time;

/// <summary>
/// Calendario de negocio de iBr Perú. Las fechas de negocio (vacaciones, ingreso, cese) son fechas
/// de calendario sin zona horaria: "hoy" se calcula siempre en Lima, no en la hora del servidor,
/// para que el cálculo FIFO no cambie si la app corre en Azure (UTC). Las marcas de auditoría van en UTC.
/// </summary>
public static class PeruTime
{
    /// <summary>Zona horaria de Lima. Usa el id IANA y cae al id de Windows si el sistema no tiene ICU.</summary>
    public static readonly TimeZoneInfo Zone = ResolveZone();

    /// <summary>Fecha de calendario actual en Perú. Única fuente de "hoy" para reglas de negocio.</summary>
    public static DateOnly PeruToday(this TimeProvider clock) => DateOnly.FromDateTime(clock.PeruNow());

    /// <summary>Fecha y hora de pared en Perú (sin zona). Para mostrar, no para guardar auditoría.</summary>
    public static DateTime PeruNow(this TimeProvider clock) =>
        TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Zone).DateTime;

    /// <summary>Marca de auditoría en UTC (<c>CreatedAt</c>, <c>UpdatedAt</c>, <c>LastChangedAt</c>, corridas).</summary>
    public static DateTime UtcStamp(this TimeProvider clock) => clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Fecha de calendario en Perú de una marca UTC. Si el valor llega sin <see cref="DateTimeKind.Utc"/>,
    /// se interpreta como UTC (así lo guardan las integraciones).
    /// </summary>
    public static DateOnly PeruDate(this DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, Zone));
    }

    private static TimeZoneInfo ResolveZone()
    {
        foreach (var id in (string[])["America/Lima", "SA Pacific Standard Time"])
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        // Perú no usa horario de verano: UTC-5 fijo es equivalente mientras eso no cambie.
        return TimeZoneInfo.CreateCustomTimeZone("IBR-PET", TimeSpan.FromHours(-5), "Hora de Perú", "Hora de Perú");
    }
}
