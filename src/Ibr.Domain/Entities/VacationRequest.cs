namespace Ibr.Domain.Entities;

public class VacationRequest
{
    public int VacationId { get; set; }
    public int EmployeeId { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public decimal CalendarDays { get; set; }
    public decimal WorkingDays { get; set; }
    public string Status { get; set; } = null!;
    public int? VacationTypeId { get; set; }
    /// <summary>
    /// Estado del mapeo FIFO del asistente de importación: <c>Pendiente</c>, <c>Mapeada</c> o
    /// <c>Ignorada</c>. El código del tipo se obtiene por JOIN con <c>Vacaciones_Definitions</c>.
    /// </summary>
    public string EstadoMapeo { get; set; } = VacationRequestMapeoEstado.Pendiente;
    public DateTime? RequestedAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime? CreatedAt { get; set; }
    public bool? RequiereAuditoria { get; set; }
    public DateTime? FechaDeteccionAnulacion { get; set; }

    public Employee Employee { get; set; } = null!;
}

/// <summary>Valores de <c>Solicitudes_Vacaciones.EstadoMapeo</c>.</summary>
public static class VacationRequestMapeoEstado
{
    public const string Pendiente = "Pendiente";
    public const string Corte = "Corte";
    public const string MapeadaTemp = "Mapeada_Temp";
    public const string Mapeada = "Mapeada";
    public const string Ignorada = "Ignorada";
}


