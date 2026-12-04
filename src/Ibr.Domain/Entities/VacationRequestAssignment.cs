namespace Ibr.Domain.Entities;

/// <summary>
/// Detalle del reparto de una solicitud entre bolsas y periodos. El asiento (los días que restan)
/// está en <see cref="VacationMovement"/> enlazado por <see cref="MovementId"/>. Tabla
/// <c>Solicitud_Asignaciones</c>; evidencia inmutable de <c>Solicitudes_Vacaciones</c>.
/// </summary>
public class VacationRequestAssignment
{
    public int Id { get; set; }
    public int VacationId { get; set; }
    public int MovementId { get; set; }

    /// <summary>Ver <see cref="VacationMovementBag"/>.</summary>
    public string Bag { get; set; } = null!;
    public string? Period { get; set; }

    /// <summary>Días asignados a esta bolsa/periodo (magnitud positiva).</summary>
    public decimal Days { get; set; }

    public string? VinculoLaboralId { get; set; }
    public string? EarningPeriodId { get; set; }

    public DateTime CreatedAt { get; set; }

    public VacationRequest Request { get; set; } = null!;
    public VacationMovement Movement { get; set; } = null!;
}
