namespace Ibr.Domain.Entities;

/// <summary>
/// Rastro de una acción auditada sobre un asiento (hoy: marcar/desmarcar acumulada). Permite cambiar
/// el atributo <see cref="VacationMovement.EsAcumulada"/> sin un UPDATE silencioso. Tabla
/// <c>Vacaciones_Movimientos_Auditoria</c>.
/// </summary>
public class VacationMovementAudit
{
    public int Id { get; set; }
    public int MovementId { get; set; }
    public string Action { get; set; } = VacationMovementAuditAction.MarcarAcumulada;
    public bool PreviousValue { get; set; }
    public bool NewValue { get; set; }
    public string Reason { get; set; } = null!;
    public string Actor { get; set; } = null!;
    public DateTime Date { get; set; }

    public VacationMovement Movement { get; set; } = null!;
}

/// <summary>Valores de <c>Vacaciones_Movimientos_Auditoria.Accion</c>.</summary>
public static class VacationMovementAuditAction
{
    public const string MarcarAcumulada = "MarcarAcumulada";
    public const string DesmarcarAcumulada = "DesmarcarAcumulada";
}
