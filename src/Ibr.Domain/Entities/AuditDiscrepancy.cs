namespace Ibr.Domain.Entities;

/// <summary>
/// Discrepancia detectada al cruzar el Excel maestro con las tablas locales
/// (tabla <c>Auditoria_Discrepancias</c>). La escritura real ocurre en la inyección;
/// el dry run solo las calcula en memoria.
/// </summary>
public class AuditDiscrepancy
{
    public int Id { get; set; }

    public int EmployeeId { get; set; }

    /// <summary>Tipo de error (ver constantes <see cref="AuditDiscrepancyType"/>).</summary>
    public string ErrorType { get; set; } = null!;

    /// <summary>Detalle legible con periodo, días de Buk y días calculados.</summary>
    public string Detail { get; set; } = null!;

    /// <summary>Marca UTC de la detección.</summary>
    public DateTime Date { get; set; }

    public Employee Employee { get; set; } = null!;
}
