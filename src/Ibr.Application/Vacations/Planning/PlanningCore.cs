namespace Ibr.Application.Vacations.Planning;

/// <summary>Estados de dominio. No existe CONFIRMED: APPROVED se etiqueta "Confirmado" en la UI.</summary>
public enum VacationBlockState
{
    Planned,
    PendingApproval,
    Approved,
    Taken,
    Cancelled,
    Rejected
}

public static class VacationBlockStates
{
    public static bool IsLive(VacationBlockState state) => state is
        VacationBlockState.Planned or VacationBlockState.PendingApproval or
        VacationBlockState.Approved or VacationBlockState.Taken;

    public static bool IsFirm(VacationBlockState state) => state is
        VacationBlockState.Approved or VacationBlockState.Taken;

    public static bool IsTentative(VacationBlockState state) => state is
        VacationBlockState.Planned or VacationBlockState.PendingApproval;

    public static bool CanTransition(VacationBlockState from, VacationBlockState to) => (from, to) switch
    {
        (VacationBlockState.Planned, VacationBlockState.PendingApproval) => true,
        (VacationBlockState.Planned, VacationBlockState.Approved) => true,
        (VacationBlockState.Planned, VacationBlockState.Cancelled) => true,
        (VacationBlockState.PendingApproval, VacationBlockState.Approved) => true,
        (VacationBlockState.PendingApproval, VacationBlockState.Rejected) => true,
        (VacationBlockState.PendingApproval, VacationBlockState.Cancelled) => true,
        (VacationBlockState.Approved, VacationBlockState.Taken) => true,
        (VacationBlockState.Approved, VacationBlockState.Cancelled) => true,
        _ => false
    };

    /// <summary>Un estado APPROVED se convierte en TAKEN cuando C4 ya consumió los días.</summary>
    public static VacationBlockState DeriveFromBuk(VacationBlockState mapped, bool consumedInC4) =>
        mapped == VacationBlockState.Approved && consumedInC4 ? VacationBlockState.Taken : mapped;
}

/// <summary>Resultado de mapear el status crudo de Buk a estado de dominio.</summary>
public sealed record BukStatusMapping(string Raw, VacationBlockState? State, bool RequiresReview);

public static class BukStatusMap
{
    /// <summary>
    /// Status conocidos en el código: submitted, pre_approved, approved, rejected,
    /// signature_required, cancelled/canceled. Cualquier otro se deja en revisión.
    /// </summary>
    public static BukStatusMapping Map(string? status, bool deletedInBuk = false)
    {
        var raw = (status ?? string.Empty).Trim().ToLowerInvariant();
        if (deletedInBuk)
        {
            // Buk borra la solicitud por completo: se conserva como REJECTED y RequiereAuditoria.
            return new(raw, VacationBlockState.Rejected, true);
        }

        return raw switch
        {
            "submitted" => new(raw, VacationBlockState.PendingApproval, false),
            "pre_approved" => new(raw, VacationBlockState.PendingApproval, false),
            "signature_required" => new(raw, VacationBlockState.PendingApproval, false),
            "approved" => new(raw, VacationBlockState.Approved, false),
            "rejected" => new(raw, VacationBlockState.Rejected, false),
            "cancelled" or "canceled" => new(raw, VacationBlockState.Cancelled, false),
            "" => new(raw, null, true),
            _ => new(raw, null, true)
        };
    }
}

public enum VacationMode
{
    Preventivo,
    Vencimiento,
    Salvacion,
    Exceso
}

/// <summary>
/// FREEZE: Legales_Vencidas no son elegibles para nuevas solicitudes/plan.
/// CARRY: sí son elegibles y FIFO las consume primero.
/// No mueve datos: solo cambia el total y la urgencia que piensa el motor.
/// </summary>
public enum ExpiredDaysPolicy
{
    Freeze,
    Carry
}

public sealed record AvailabilityInput(
    int LegalCents,
    int TruncasCents,
    int VencidasCents,
    int AcumuladasCents,
    ExpiredDaysPolicy Policy);

/// <summary>
/// Los días se separan por tipo de bolsa. No se agrega "vencidas" dos veces:
/// LegalExpired y AcumuladasExpired son clasificaciones del mismo ledger.
/// </summary>
public sealed record AvailabilityBucketsInput(
    int LegalCurrentCents,
    int TruncasCurrentCents,
    int AcumuladasCurrentCents,
    int LegalExpiredCents,
    int AcumuladasExpiredCents,
    ExpiredDaysPolicy Policy,
    int HoldCents = 0);

public sealed record AvailabilityResult(
    int UsableCents,
    int ExcludedVencidasCents,
    int LegalCents,
    int TruncasCents,
    int VencidasCents,
    int AcumuladasCents);

public static class AvailabilityCalculator
{
    /// <summary>
    /// CARRY: todo entra. FREEZE: excluye solo LegalExpired; las Acumuladas
    /// vencidas siempre se consumen porque su bolsa lo permite.
    /// </summary>
    public static AvailabilityResult Calculate(AvailabilityBucketsInput input)
    {
        var current = Math.Max(0, input.LegalCurrentCents)
            + Math.Max(0, input.TruncasCurrentCents)
            + Math.Max(0, input.AcumuladasCurrentCents);
        var legalExpired = Math.Max(0, input.LegalExpiredCents);
        var acumuladasExpired = Math.Max(0, input.AcumuladasExpiredCents);
        var excluded = input.Policy == ExpiredDaysPolicy.Freeze ? legalExpired : 0;
        var usable = current + acumuladasExpired;
        if (input.Policy == ExpiredDaysPolicy.Carry) usable += legalExpired;
        usable = Math.Max(0, usable - Math.Max(0, input.HoldCents));

        return new AvailabilityResult(
            usable,
            excluded,
            input.LegalCurrentCents,
            input.TruncasCurrentCents,
            legalExpired + acumuladasExpired,
            input.AcumuladasCurrentCents);
    }

    /// <summary>Compatibilidad: en el modelo antiguo Vencidas era siempre Legal.</summary>
    public static AvailabilityResult Calculate(AvailabilityInput input) =>
        Calculate(new AvailabilityBucketsInput(
            input.LegalCents,
            input.TruncasCents,
            input.AcumuladasCents,
            input.VencidasCents,
            0,
            input.Policy));
}

/// <summary>Franja de elección: cubre primero el riesgo y deja hasta MaxChoiceDays libres.</summary>
public sealed record ChoiceBandInput(int UsableCents, int RiskToCoverCents, int MaxChoiceDays = 5);

public sealed record ChoiceBandResult(
    int ObligatoryCents,
    int ChoiceCents,
    int ForcedCents,
    bool Forced);

public static class ChoiceBandCalculator
{
    public static ChoiceBandResult Calculate(ChoiceBandInput input)
    {
        var usable = Math.Max(0, input.UsableCents);
        var risk = Math.Max(0, input.RiskToCoverCents);
        var obligatory = Math.Min(usable, risk);
        var choice = Math.Min(Math.Max(0, input.MaxChoiceDays) * 100, Math.Max(0, usable - risk));
        return new ChoiceBandResult(obligatory, choice, Math.Max(0, risk - usable), risk > usable);
    }
}

public static class PlanningErrors
{
    public const string DecimalPendiente = "DECIMAL_PENDIENTE";
    public const string DecimalYaAsignado = "DECIMAL_YA_ASIGNADO";
    public const string CancelTakenForbidden = "CANCEL_TAKEN_FORBIDDEN";
    public const string CancelBlockedByPolicy = "CANCEL_BLOCKED_BY_POLICY";
    public const string CancelBlockedByAdelanto = "CANCEL_BLOCKED_BY_ADELANTO";
    public const string ReplanExceedsAdelanto = "REPLAN_EXCEEDS_ADELANTO";
    public const string ReplanExceedsMaxGoce = "REPLAN_EXCEEDS_MAX_GOCE";
    public const string ReplanExceedsTotal = "REPLAN_EXCEEDS_TOTAL";
    public const string SequenceGap = "SEQUENCE_GAP";
    public const string TDrift = "T_DRIFT";
    public const string IrrecoverablePending = "IRRECOVERABLE_PENDING";
    public const string ChangeRequestRequired = "CHANGE_REQUEST_REQUIRED";
    public const string LegacyValidationPending = "LEGACY_VALIDATION_PENDING";
    public const string NotSupportedYet = "NOT_SUPPORTED_YET";
}

public static class PlanningCents
{
    public static int FromDays(decimal days) =>
        checked((int)decimal.Round(days * 100m, 0, MidpointRounding.AwayFromZero));

    public static decimal ToDays(int cents) => cents / 100m;

    public static int Fraction(int totalCents) => ((totalCents % 100) + 100) % 100;

    public static int FloorDaysCents(int cents) => cents - Fraction(cents);

    public static int CeilDays(int cents) => (cents + 99) / 100;
}

/// <summary>Catálogo configurable de resoluciones para días irrecuperables.</summary>
public sealed record IrrecoverableCatalogItem(
    string Code,
    string Label,
    bool RequiresLegalReview,
    bool Enabled = true);

public sealed record IrrecoverableResolution(
    string Code,
    string CatalogCode,
    string Note,
    string DecidedBy,
    DateTimeOffset DecidedAt);

/// <summary>Solicitud de cambio para acciones que requieren aprobación de Remuneraciones.</summary>
public sealed record PlanningChangeRequest(
    long Id,
    int RequesterEmployeeId,
    int TargetEmployeeId,
    int PeriodId,
    string Type,
    string PayloadJson,
    string State,
    string Reason,
    DateTimeOffset CreatedAt,
    int? ReviewedByEmployeeId = null,
    DateTimeOffset? ReviewedAt = null,
    string? ReviewReason = null)
{
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
}
