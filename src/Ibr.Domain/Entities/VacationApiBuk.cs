namespace Ibr.Domain.Entities;

/// <summary>
/// Capa 3 (API): devengo de vacaciones devuelto por Buk (<c>earned_vacations</c>). Espejo de la API,
/// una fila por periodo reportado. Tabla <c>Vacaciones_ApiBuk</c>.
/// </summary>
public class VacationApiBuk
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    /// <summary>
    /// Definición de Buk. La bolsa no se decide por su id (no hay whitelist 8/12/16): manda el
    /// catálogo dinámico de <c>Vacaciones_Definitions</c> (proporcional → Truncas; tipo/nombre
    /// "vencida" → Vencidas; cualquier otra → Legales).
    /// </summary>
    public int? VacationDefinitionId { get; set; }
    public DateOnly PeriodStartDate { get; set; }
    public DateOnly? PeriodEndDate { get; set; }
    public decimal EarnedDays { get; set; }
    public bool IsProportional { get; set; }
    /// <summary>Fecha en que Buk reconoció el devengo; base de la regla de vencimiento.</summary>
    public DateOnly? EarnedAt { get; set; }
    /// <summary>Buk ya compensó estos días: no forman saldo disponible.</summary>
    public bool Compensated { get; set; }
    public DateOnly? ExpirationDate { get; set; }
    /// <summary>Marca UTC de la última sincronización de la fila.</summary>
    public DateTime SyncedAt { get; set; }

    public Employee Employee { get; set; } = null!;
}
