namespace Ibr.Domain.Entities;

/// <summary>Auditoría de conciliaciones manuales entre planes locales y solicitudes Buk.</summary>
public class PlanificacionConciliacionLog
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public string Accion { get; set; } = null!;
    public string? PlanIds { get; set; }
    public string? SolicitudIds { get; set; }
    public string? ConnectId { get; set; }
    public string? Justificacion { get; set; }
    /// <summary>Evidencia del plan/solicitud antes de la decisión, en JSON.</summary>
    public string? AntesJson { get; set; }
    /// <summary>Evidencia después de la decisión, en JSON.</summary>
    public string? DespuesJson { get; set; }
    public int UsuarioEmployeeId { get; set; }
    public DateTime Fecha { get; set; }

    public Employee Employee { get; set; } = null!;
    public Employee UsuarioEmployee { get; set; } = null!;
}

public static class PlanificacionConciliacionAccion
{
    public const string Conciliar = "CONCILIAR";
    public const string Rechazar = "RECHAZAR";
    public const string Emparejar = "EMPAREJAR";
    public const string EliminarGrupo = "ELIMINAR_GRUPO";
    public const string Adaptar = "ADAPTAR_PLAN";
    public const string Mantener = "MANTENER_PLAN";
    public const string IncorporarSolicitud = "INCORPORAR_SOLICITUD";
}
