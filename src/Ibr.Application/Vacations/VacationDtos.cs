namespace Ibr.Application.Vacations;

public sealed record VacationKpisDto(int Approved, int Pending, int Rejected, int SignatureRequired);

public sealed record VacationRequestDto(
    int VacationId,
    int EmployeeId,
    string EmployeeName,
    string? EmployeeEmail,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal CalendarDays,
    decimal WorkingDays,
    string Status,
    int? VacationTypeId,
    DateTime? RequestedAt,
    DateTime? ApprovedAt,
    /// <summary>Buk eliminó la solicitud: sigue guardada local pero ya no aparece en el feed.</summary>
    bool RequiereAuditoria = false,
    /// <summary>Hora UTC en que la sincronización detectó por primera vez la eliminación.</summary>
    DateTime? FechaDeteccionAnulacion = null)
{
    /// <summary>Bandera de auditoría: la solicitud fue borrada en Buk y se usa para la auto-limpieza de planes.</summary>
    public bool FueEliminada => RequiereAuditoria;
}

public static class VacationPlanningRequestMatchStatus
{
    public const string Planned = "Planificada";
    public const string Unplanned = "Sin planificación";
    public const string DifferentDates = "Fechas diferentes";
}

/// <summary>Solicitud pendiente de Buk y su correspondencia informativa, sin mutaciones de conciliación.</summary>
public sealed record VacationPendingPlanningRequestDto(
    int VacationId, int EmployeeId, string EmployeeName, string? EmployeeEmail,
    DateOnly StartDate, DateOnly EndDate, decimal CalendarDays, decimal WorkingDays,
    string Status, int? PlanId, DateOnly? PlanStartDate, DateOnly? PlanEndDate,
    string PlanningMatchStatus);

public sealed record VacationRequestFilterDto(
    string? Employee,
    DateOnly? StartFrom,
    string? Status);

public sealed record EmployeeSearchDto(int EmployeeId, string FullName, string Email);

/// <summary>
/// Una asignación real del motor FIFO: cuántos días de una solicitud consumió un periodo.
/// Si la solicitud se parte entre dos periodos, existen dos filas con el mismo <see cref="RequestId"/>.
/// </summary>
public sealed record VacationFifoAllocationDto(
    int RequestId,
    DateOnly RequestDate,
    int PeriodId,
    string PeriodLabel,
    decimal Days,
    string? RequestType,
    bool IsSplit,
    decimal OtherPeriodDays,
    decimal RequestDays,
    DateOnly AllocationStart,
    DateOnly AllocationEnd,
    /// <summary>Fila de ajuste de Caja B para que el consumo mostrado coincida con Buk.</summary>
    bool IsAdjustment = false);

public sealed record VacationPeriodDto(
    int PeriodId,
    DateOnly PeriodStartDate,
    DateOnly PeriodEndDate,
    decimal EarnedDays,
    decimal UsedDays,
    decimal RemainingDays,
    DateOnly? ExpirationDate,
    bool IsProportional,
    int? VacationDefinitionId = null,
    string? DefinitionName = null,
    string? DefinitionCode = null,
    bool EsNoVencible = false,
    bool EsVencidasPorBuk = false,
    /// <summary>El remanente de este periodo normal ya fue transferido a la Caja B (Def-16).</summary>
    bool EsTransferido = false,
    /// <summary>Desglose auditable de solicitudes que consumieron este periodo.</summary>
    IReadOnlyList<VacationFifoAllocationDto>? Allocations = null,
    /// <summary>Bolsa del ledger: prioritaria, normal, compra o trunca.</summary>
    string TipoBolsa = "normal");

public sealed record EmployeeVacationDto(
    int EmployeeId,
    string EmployeeName,
    string EmployeeEmail,
    decimal TotalEarned,
    decimal TotalTaken,
    decimal CurrentBalance,
    IReadOnlyList<VacationPeriodDto> Periods,
    /// <summary>Stock exacto de <c>legales</c> en Buk; null si aún no se sincronizó.</summary>
    decimal? BukLegales = null,
    /// <summary>Stock exacto de <c>legales_vencidas</c> en Buk; null si aún no se sincronizó.</summary>
    decimal? BukLegalesVencidas = null,
    /// <summary>Caja A mostrada: el stock <c>legales</c> de Buk (o el local si aún no se sincronizó).</summary>
    decimal CajaADisponible = 0,
    /// <summary>Caja B mostrada: el stock <c>legales_vencidas</c> de Buk (o el local si aún no se sincronizó).</summary>
    decimal CajaBDisponible = 0,
    /// <summary>Σ físicas Def-16 − stock de Buk. Nada se parchea: si es distinto de cero hay que re-sincronizar.</summary>
    decimal? DescuadreCajaB = null,
    /// <summary>Saldo disponible de la bolsa prioritaria (vencidas/acumuladas).</summary>
    decimal DiasPrioritarios = 0,
    /// <summary>Saldo disponible de la bolsa normal.</summary>
    decimal DiasNormales = 0,
    /// <summary>Saldo disponible de la bolsa trunca.</summary>
    decimal DiasTruncas = 0,
    /// <summary>Días prioritarios históricos que Buk ya descontó (solo referencia de reconciliación).</summary>
    decimal DiasHistoricosPrioritarios = 0,
    /// <summary>Vencimiento más próximo de la bolsa prioritaria, si queda saldo.</summary>
    DateOnly? PrioridadVencimiento = null,
    /// <summary>El empleado tiene ledger maestro inyectado desde el Excel.</summary>
    bool EsLedgerMaestro = false)
{
    public decimal TotalBuk => (BukLegales ?? CajaADisponible) + (BukLegalesVencidas ?? CajaBDisponible);

    /// <summary>Total del ledger maestro (prioritaria + normal + trunca).</summary>
    public decimal TotalLedger => DiasPrioritarios + DiasNormales + DiasTruncas;

    /// <summary>Alerta de sincronización: las filas Def-16 reales no suman lo que reporta Buk.</summary>
    public bool HayDescuadre => DescuadreCajaB is { } delta && delta != decimal.Zero;

    /// <summary>La diferencia es histórica (Buk ya la descontó), no un error de sincronización.</summary>
    public bool EsReconciliacionHistorica => DiasHistoricosPrioritarios > 0;
}
