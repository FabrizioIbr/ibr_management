using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

/// <summary>
/// Vista pura de un asiento del Ledger con las dimensiones que la especificación exige y que la
/// entidad persistida todavía no expone (vínculo, período de devengo, reverso y clave idempotente).
/// <see cref="FromMovement"/> permite proyectar los datos actuales sin tocar el esquema: las
/// dimensiones nuevas se llenan en la fase de persistencia (4), no en esta.
/// </summary>
public sealed record VacationLedgerEntry(
    int Id,
    int EmployeeId,
    string Type,
    string? Bag,
    string? Period,
    DateOnly Date,
    decimal Days,
    string State = VacationMovementState.Vigente,
    bool EsAcumulada = false,
    string? VinculoLaboralId = null,
    string? EarningPeriodId = null,
    int? ReversalOfMovementId = null,
    string? PostingKey = null,
    string? ReferenceType = null,
    int? ReferenceId = null,
    string? SourceRecordKey = null,
    string? ClassificationBag = null,
    decimal AccumulatedEvidence = 0m)
{
    public bool IsActive =>
        string.Equals(State, VacationMovementState.Vigente, StringComparison.OrdinalIgnoreCase);

    public static VacationLedgerEntry FromMovement(
        VacationMovement movement,
        string? vinculoLaboralId = null,
        string? earningPeriodId = null,
        int? reversalOfMovementId = null,
        string? postingKey = null)
    {
        ArgumentNullException.ThrowIfNull(movement);

        return new VacationLedgerEntry(
            movement.Id,
            movement.EmployeeId,
            movement.Type,
            movement.Bag,
            movement.Period,
            movement.Date,
            movement.Days,
            movement.State,
            movement.EsAcumulada,
            vinculoLaboralId,
            earningPeriodId,
            reversalOfMovementId,
            postingKey,
            movement.ReferenceType,
            movement.ReferenceId,
            movement.SourceRecordKey);
    }
}

/// <summary>
/// Día de reserva aprobada. La reserva no es un asiento: resta disponibilidad, no saldo pendiente.
/// El mismo día de calendario no se descuenta dos veces aunque lo aporten solicitudes distintas;
/// los IDs se conservan para mostrar el conflicto.
/// </summary>
public sealed record VacationReservationDay(
    int VacationId,
    DateOnly Date,
    decimal Days = 1m,
    string? VinculoLaboralId = null,
    string? Period = null,
    string? Bag = null,
    int EmployeeId = 0)
{
    /// <summary>La reserva tiene período explícito; se imputa directamente a esa fila.</summary>
    public bool HasPeriod => !string.IsNullOrWhiteSpace(Period);

    /// <summary>Evidencia suficiente para asignarla por FIFO: bolsa conocida sin período explícito.</summary>
    public bool CanFifoByBag => !HasPeriod && !string.IsNullOrWhiteSpace(Bag);
}

/// <summary>Solicitudes que reservan el mismo día: se conservan todas y se reporta el conflicto.</summary>
public sealed record VacationReservationConflict(DateOnly Date, IReadOnlyList<int> VacationIds);

/// <summary>
/// Documento de convenio AC-VN. Es metadato: no crea derechos ni devuelve consumos pasados. Solo
/// permite rescatar días documentados y no consumidos del período de origen.
/// </summary>
public sealed record VacationConvention(
    int EmployeeId,
    string? VinculoLaboralId,
    string OriginPeriod,
    decimal DocumentedDays,
    decimal AvailableNonConsumedDays,
    DateOnly ExpirationDate);

/// <summary>
/// Cuenta por vínculo/período/bolsa con las dimensiones contables separadas. El saldo pendiente no
/// incluye reservas; el disponible descuenta la reserva asignada al período.
/// </summary>
public sealed record VacationLedgerAccountRow(
    int EmployeeId,
    string? VinculoLaboralId,
    string Period,
    string BagType,
    decimal DerechosGenerados,
    decimal TruncasGeneradas,
    decimal GoceEfectivo,
    decimal Compensaciones,
    decimal VencimientosTraspasos,
    decimal SaldoPendiente,
    decimal ReservasAprobadas,
    decimal SaldoDisponible,
    decimal SaldoEnSuspense,
    decimal DiasAcumulados = 0m)
{
    /// <summary>
    /// False cuando el asiento no tiene vínculo inequívoco. Se conserva aislado por empleado y no
    /// participa de la disponibilidad operativa.
    /// </summary>
    public bool EsOperativa { get; init; } = true;
}

/// <summary>Retenciones que no se imputan a un período pero sí restringen un vínculo concreto.</summary>
public sealed record VacationVinculoHold(
    int EmployeeId,
    string VinculoLaboralId,
    decimal ReservasSinAsignar,
    decimal Suspense);

/// <summary>Resultado de validar un consumo contra período, vínculo y global.</summary>
public sealed record VacationConsumptionCheck(
    bool Allowed,
    decimal DisponiblePeriodo,
    decimal DisponibleVinculo,
    decimal DisponibleGlobal,
    string? Motivo);

/// <summary>
/// Resumen global del Ledger. <c>TotalDisponible = TotalSaldoPendiente − TotalReservas − TotalSuspense</c>.
/// Las reservas y el suspense se descuentan una sola vez en el global; las filas por período ya
/// muestran su propio descuento y no se agregan entre sí para volver a restar holds.
/// </summary>
public sealed record VacationLedgerAccountSummary(
    IReadOnlyList<VacationLedgerAccountRow> Rows,
    decimal TotalSaldoPendiente,
    decimal TotalReservas,
    decimal TotalSuspense,
    decimal TotalDisponible,
    IReadOnlyList<VacationReservationConflict> Conflicts)
{
    /// <summary>Clasificación reutilizada de <see cref="VacationBagFifo"/> para el total proyectado.</summary>
    public VacationBagBalance BagBalance { get; init; } = new(0m, 0m, 0m, 0m);

    /// <summary>Saldo pendiente de filas sin vínculo inequívoco; no es disponibilidad operativa.</summary>
    public decimal TotalNoOperativo { get; init; }

    /// <summary>Reservas únicas que no pudieron imputarse a ninguna fila operativa.</summary>
    public decimal ReservasSinAsignar { get; init; }

    /// <summary>Retenciones por vínculo que no se distribuyen por FIFO.</summary>
    public IReadOnlyList<VacationVinculoHold> Holds { get; init; } = [];

    /// <summary>Históricos negativos sin enlace: evidencia conservada, sin disponibilidad operativa.</summary>
    public IReadOnlyList<VacationLedgerEntry> ReviewEntries { get; init; } = [];

    public IReadOnlyList<VacationLedgerAccountRow> SuspenseRows =>
        Rows.Where(row => row.SaldoEnSuspense != 0m).ToList();

    /// <summary>
    /// Guarda operativa global: el planificador no debe consumir si los días comprometidos dejan el
    /// disponible global por debajo de lo solicitado. Para consumos concretos usar la sobrecarga
    /// por empleado/vínculo/período.
    /// </summary>
    public bool PuedeConsumir(decimal days) => TotalDisponible >= days;

    /// <summary>
    /// Valida un consumo concreto. Nunca usa saldo de otro empleado o vínculo para cubrir una
    /// retención: exige cuenta operativa, disponibilidad del período y disponibilidad del vínculo
    /// después de sus reservas sin asignar y su suspense.
    /// </summary>
    public VacationConsumptionCheck PuedeConsumir(
        int employeeId,
        string? vinculoLaboralId,
        string period,
        decimal days)
    {
        if (days <= 0m)
            return new VacationConsumptionCheck(true, 0m, 0m, TotalDisponible, null);

        if (string.IsNullOrWhiteSpace(vinculoLaboralId))
            return new VacationConsumptionCheck(false, 0m, 0m, TotalDisponible, "Sin vínculo operativo.");

        var vinculo = vinculoLaboralId.Trim();
        var vinculoRows = Rows
            .Where(row => row.EsOperativa
                && row.EmployeeId == employeeId
                && Same(row.VinculoLaboralId, vinculo)
                && row.BagType != "Suspense")
            .ToList();

        if (vinculoRows.Count == 0)
            return new VacationConsumptionCheck(false, 0m, 0m, TotalDisponible, "Sin cuenta operativa para el vínculo.");

        var periodAvailable = vinculoRows
            .Where(row => string.Equals(row.Period, period, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.SaldoDisponible);

        var hold = Holds.FirstOrDefault(item =>
            item.EmployeeId == employeeId && Same(item.VinculoLaboralId, vinculo));

        var vinculoAvailable = vinculoRows.Sum(row => row.SaldoDisponible)
            - (hold?.ReservasSinAsignar ?? 0m)
            - (hold?.Suspense ?? 0m);

        if (periodAvailable < days)
            return new VacationConsumptionCheck(false, periodAvailable, vinculoAvailable, TotalDisponible,
                "Disponibilidad del período insuficiente.");

        if (vinculoAvailable < days)
            return new VacationConsumptionCheck(false, periodAvailable, vinculoAvailable, TotalDisponible,
                "Disponibilidad del vínculo insuficiente después de reservas y suspense.");

        // TotalDisponible es informativo: un déficit global causado por otro vínculo no veta una
        // operación local con período y vínculo suficientes.
        return new VacationConsumptionCheck(true, periodAvailable, vinculoAvailable, TotalDisponible, null);
    }

    private static bool Same(string? left, string? right) =>
        string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Pierna de un asiento propuesto por la contabilidad pura (aún no persistida).</summary>
public sealed record VacationLedgerDraftLeg(
    string Type,
    string? Bag,
    string? Period,
    decimal Days,
    bool EsAcumulada = false,
    string? PostingKey = null);
