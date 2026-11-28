namespace Ibr.Domain.Entities;

/// <summary>
/// Caso mensual de alerta para un aprobador. Hay una fila por período, tipo y aprobador:
/// los colaboradores involucrados viven en <see cref="VacationAlertDetail"/> y los correos en
/// <see cref="VacationAlertNotification"/>.
/// </summary>
public class VacationAlert
{
    public int AlertId { get; set; }
    public DateOnly Periodo { get; set; }
    public string Tipo { get; set; } = VacationAlertType.Riesgo;
    public int AprobadorEmployeeId { get; set; }
    public string? AprobadorEmail { get; set; }
    public int? AprobadorOriginalEmployeeId { get; set; }
    public DateTime AprobadorDesdeEl { get; set; }
    public DateTime? ReasignadaEl { get; set; }
    public int? GerenteEmployeeId { get; set; }
    public string Etapa { get; set; } = VacationAlertStage.Planificacion;
    public string Estado { get; set; } = VacationAlertState.Abierta;
    public decimal DiasRiesgoTotal { get; set; }
    public decimal DiasPlanificados { get; set; }
    public decimal DiasEjecutados { get; set; }
    public decimal DiasDevengoTotal { get; set; }
    public DateOnly FechaInicio { get; set; }
    public DateOnly? FechaVencePlan { get; set; }
    public DateOnly? FechaVenceEjecucion { get; set; }
    public DateTime? CerradaEl { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public Employee Aprobador { get; set; } = null!;
    public Employee? AprobadorOriginal { get; set; }
    public Employee? Gerente { get; set; }
    public ICollection<VacationAlertDetail> Detalles { get; set; } = new List<VacationAlertDetail>();
    public ICollection<VacationAlertNotification> Notificaciones { get; set; } = new List<VacationAlertNotification>();
}

public static class VacationAlertType
{
    public const string Riesgo = "Riesgo";
    public const string Devengo = "Devengo";
}

public static class VacationAlertStage
{
    public const string Planificacion = "Planificacion";
    public const string Ejecucion = "Ejecucion";
    public const string Cerrada = "Cerrada";
}

public static class VacationAlertState
{
    public const string Abierta = "Abierta";
    public const string EnPlazo = "EnPlazo";
    public const string Recordatorio = "Recordatorio";
    public const string Prorroga = "Prorroga";
    public const string Escalada = "Escalada";
    public const string Completada = "Completada";
    public const string SinRespuesta = "SinRespuesta";
    public const string Reasignada = "Reasignada";
}
