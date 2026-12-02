namespace Ibr.Domain.Entities;

/// <summary>
/// Outbox y auditoría de correos de alertas. Una fila por envío o intento: el HTML se guarda
/// completo para poder mostrar exactamente lo que recibió el aprobador.
/// </summary>
public class VacationAlertNotification
{
    public int NotificacionId { get; set; }
    public int AlertId { get; set; }
    public string TipoEvento { get; set; } = VacationAlertNotificationEvent.Inicial;
    public string Destinatario { get; set; } = null!;
    public string? CC { get; set; }
    public string Asunto { get; set; } = null!;
    public string CuerpoHtml { get; set; } = null!;
    public string Estado { get; set; } = VacationAlertNotificationState.Pendiente;
    public DateTime ProgramadaEl { get; set; }
    public DateTime? EnviadaEl { get; set; }
    public int Intentos { get; set; }
    public DateTime? ProximoIntentoEl { get; set; }
    public string? Error { get; set; }
    public string ClaveIdempotencia { get; set; } = null!;
    public DateTime CreatedAt { get; set; }

    public VacationAlert Alert { get; set; } = null!;
}

public static class VacationAlertNotificationEvent
{
    public const string Inicial = "Inicial";
    public const string Recordatorio = "Recordatorio";
    public const string Prorroga = "Prorroga";
    public const string Escalamiento = "Escalamiento";
    public const string Reasignacion = "Reasignacion";
    public const string Cierre = "Cierre";
}

public static class VacationAlertNotificationState
{
    public const string Pendiente = "Pendiente";
    public const string Enviando = "Enviando";
    public const string Enviada = "Enviada";
    public const string Error = "Error";
    public const string Cancelada = "Cancelada";
}
