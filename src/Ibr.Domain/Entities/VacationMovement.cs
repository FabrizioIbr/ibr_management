namespace Ibr.Domain.Entities;

/// <summary>
/// Asiento del libro de vacaciones. El saldo NO se guarda: se calcula sumando <see cref="Days"/>
/// de los movimientos vigentes por empleado, periodo y bolsa. Tabla <c>Vacaciones_Movimientos</c>.
/// </summary>
public class VacationMovement
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }

    /// <summary>Ver <see cref="VacationMovementType"/>. Sin <c>Adelanto</c>: lo adelantado se clasifica por bolsa/periodo.</summary>
    public string Type { get; set; } = VacationMovementType.Devengo;

    /// <summary>Ver <see cref="VacationMovementBag"/>. Nulo solo en un Goce repartido entre varias bolsas.</summary>
    public string? Bag { get; set; }

    /// <summary>Etiqueta del periodo, ej. <c>2024-2025</c>.</summary>
    public string? Period { get; set; }

    /// <summary>Fecha de negocio del hecho (no la marca de auditoría).</summary>
    public DateOnly Date { get; set; }

    /// <summary>Días con signo: positivo suma, negativo resta. Nunca cero.</summary>
    public decimal Days { get; set; }

    /// <summary>Entidad que originó el asiento: <c>Solicitud</c>, <c>Traspaso</c>, <c>Vencimiento</c>, <c>Cierre</c>, <c>Manual</c>.</summary>
    public string? ReferenceType { get; set; }
    public int? ReferenceId { get; set; }

    public string? Reason { get; set; }

    /// <summary>Ver <see cref="VacationMovementState"/>. Anular cambia el estado; nunca se borra.</summary>
    public string State { get; set; } = VacationMovementState.Vigente;

    public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }

    public string? VoidedBy { get; set; }
    public DateTime? VoidedAt { get; set; }
    public string? VoidReason { get; set; }

    /// <summary>
    /// Atributo de una <c>Legales_Vencida</c> no indemnizada. No crea bolsa ni traspaso y no altera
    /// el saldo: solo la etiqueta como acumulada para el reporte.
    /// </summary>
    public bool EsAcumulada { get; set; }

    /// <summary>
    /// Goce anterior reemplazado por este. Si no es nulo, la solicitud ya fue reasignada y la
    /// propuesta FIFO no debe reprocesarla.
    /// </summary>
    public int? PreviousMovementId { get; set; }

    public Employee Employee { get; set; } = null!;
    public VacationMovement? PreviousMovement { get; set; }
}

/// <summary>Valores de <c>Vacaciones_Movimientos.TipoMovimiento</c>.</summary>
public static class VacationMovementType
{
    public const string Ganadas = "Ganadas";
    public const string Tomadas = "Tomadas";
    public const string Compensadas = "Compensadas";
    public const string Vencidas = "Vencidas";

    public const string Devengo = "Devengo";
    public const string Goce = "Goce";
    public const string Compensacion = "Compensacion";
    public const string Vencimiento = "Vencimiento";
    public const string Truncas = "Truncas";
    public const string Ajuste = "Ajuste";
    public const string Cierre = "Cierre";
    public const string Traspaso = "Traspaso";
}

/// <summary>Valores de <c>Vacaciones_Movimientos.Bolsa</c> y <c>Solicitud_Asignaciones.Bolsa</c>.</summary>
public static class VacationMovementBag
{
    public const string Legales = "Legales";
    public const string LegalesVencidas = "Legales_Vencidas";
    public const string LegalesVencidasAcumuladas = "Legales_Vencidas_Acumuladas";
    public const string Acumuladas = "Acumuladas";
    public const string Truncas = "Truncas";

    /// <summary>No es un tipo de movimiento: clasifica d��as consumidos por adelantado.</summary>
    public const string Adelantadas = "Adelantadas";
    public const string Adelantada = "Adelantada";
}

/// <summary>Valores de <c>Vacaciones_Movimientos.Estado</c>.</summary>
public static class VacationMovementState
{
    public const string Vigente = "Vigente";
    public const string Anulado = "Anulado";
}

/// <summary>Valores de <c>Vacaciones_Movimientos.ReferenciaTipo</c>.</summary>
public static class VacationMovementReference
{
    public const string Solicitud = "Solicitud";
    public const string Traspaso = "Traspaso";
    public const string Vencimiento = "Vencimiento";
    public const string Cierre = "Cierre";
    public const string Manual = "Manual";
    public const string Apertura = "Apertura";
}
