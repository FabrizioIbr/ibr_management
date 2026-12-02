namespace Ibr.Domain.Entities;

/// <summary>
/// Latido del planificador. Fila única (Id = 1): la UI la usa para saber si el proceso que ejecuta
/// los cron está vivo, sin consultar la configuración de Azure.
/// </summary>
public class IntegrationSchedulerHeartbeat
{
    public int Id { get; set; }
    public string InstanceId { get; set; } = string.Empty;
    public DateTime StartedAt { get; set; }
    public DateTime LastTickAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
