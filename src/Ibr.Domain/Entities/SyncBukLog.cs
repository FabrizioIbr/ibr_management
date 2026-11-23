namespace Ibr.Domain.Entities;

/// <summary>Estados de una corrida del sync de empleados (tabla <c>SyncBukLog</c>).</summary>
public static class SyncBukStatus
{
    public const string Running = "En curso";
    public const string Completed = "Completado";
    public const string Aborted = "Abortado";
    public const string Failed = "Error";

    public static readonly IReadOnlyList<string> All = [Running, Completed, Aborted, Failed];
}

/// <summary>
/// Bitácora de cada corrida del sync de empleados con Buk. Una fila por corrida: contadores de lo
/// que pasó y, en <see cref="Detail"/>, una línea por anomalía (cambio de fecha de ingreso, vínculo
/// anterior inactivado por re-creación, alta de usuario rechazada…). No guarda datos personales
/// sensibles más allá del identificador del empleado.
/// </summary>
public class SyncBukLog
{
    public int SyncBukLogId { get; set; }

    /// <summary>Conexión de integración que se estaba ejecutando (sin FK: la bitácora sobrevive).</summary>
    public int? ConnectionId { get; set; }

    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public string Status { get; set; } = SyncBukStatus.Running;

    public int EmployeesRead { get; set; }
    public int EmployeesCreated { get; set; }
    public int EmployeesUpdated { get; set; }
    public int UsersCreated { get; set; }

    /// <summary>Vínculos activos que faltaron en la lista de Buk y quedaron pendientes de baja.</summary>
    public int MissingPending { get; set; }

    public int Deactivated { get; set; }

    /// <summary>Vínculos anteriores inactivados al detectar un vínculo nuevo de la misma persona.</summary>
    public int PersonReconciled { get; set; }

    /// <summary>Vínculos cuyo jefe no existe en la base local tras la segunda pasada.</summary>
    public int BossUnresolved { get; set; }

    /// <summary>Cantidad de líneas de <see cref="Detail"/>.</summary>
    public int Alerts { get; set; }

    /// <summary>Detalle de anomalías, una por línea (texto plano).</summary>
    public string? Detail { get; set; }
}
