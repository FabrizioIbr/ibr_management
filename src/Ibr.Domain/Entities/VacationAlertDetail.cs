namespace Ibr.Domain.Entities;

/// <summary>
/// Alcance congelado de una alerta: un colaborador y sus días de riesgo/devengo, más el avance
/// calculado contra <c>Planificacion_Vacaciones</c> y las solicitudes vigentes de Buk.
/// </summary>
public class VacationAlertDetail
{
    public int DetalleId { get; set; }
    public int AlertId { get; set; }
    public int EmployeeId { get; set; }
    public int? BossEmployeeIdActual { get; set; }
    public string? Clasificacion { get; set; }
    public decimal DiasRiesgo { get; set; }
    public decimal DiasDevengo { get; set; }
    public decimal DiasPlanificados { get; set; }
    public decimal DiasEjecutados { get; set; }
    public string Estado { get; set; } = VacationAlertDetailState.Pendiente;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public VacationAlert Alert { get; set; } = null!;
    public Employee Employee { get; set; } = null!;
    public Employee? BossActual { get; set; }
}

public static class VacationAlertDetailState
{
    public const string Pendiente = "Pendiente";
    public const string Parcial = "Parcial";
    public const string Planificado = "Planificado";
    public const string Ejecutado = "Ejecutado";
    public const string Devengo = "Devengo";
}
