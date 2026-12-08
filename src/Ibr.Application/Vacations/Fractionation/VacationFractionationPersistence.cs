namespace Ibr.Application.Vacations.Fractionation;

public static class VacationFractionationPolicyOrigin
{
    public const string Inferred = "Inferida";
    public const string Confirmed = "Confirmada";
    public const string Transition = "Transicion";
    public const string Exception = "Excepcion";

    public static bool IsValid(string? value) =>
        value is Inferred or Confirmed or Transition or Exception;
}

public static class VacationFractionationOriginType
{
    public const string Request = "Solicitud";
    public const string Plan = "Planificacion";
    public const string Purchase = "Compra";

    public static bool IsValid(string? value) =>
        value is Request or Plan or Purchase;
}

public static class VacationFractionationPersistenceMap
{
    public static string PolicyToDb(VacationFractionationPolicy policy) => policy switch
    {
        VacationFractionationPolicy.FixedFlexible7815 => nameof(VacationFractionationPolicy.FixedFlexible7815),
        VacationFractionationPolicy.LegacyFlexible => nameof(VacationFractionationPolicy.LegacyFlexible),
        VacationFractionationPolicy.CustomEntitlement => nameof(VacationFractionationPolicy.CustomEntitlement),
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy,
            "ReviewRequired no es una política persistible.")
    };

    public static VacationFractionationPolicy PolicyFromDb(string value) =>
        Enum.TryParse<VacationFractionationPolicy>(value, ignoreCase: true, out var policy)
        && policy != VacationFractionationPolicy.ReviewRequired
            ? policy
            : throw new InvalidOperationException($"Política persistida desconocida: {value}.");

    public static string BlockToDb(VacationFractionationBlock block) => block switch
    {
        VacationFractionationBlock.Fixed7 => "Fijo7",
        VacationFractionationBlock.Fixed8 => "Fijo8",
        VacationFractionationBlock.Flexible => "Flexible",
        VacationFractionationBlock.Unclassified => "NoResuelta",
        _ => throw new ArgumentOutOfRangeException(nameof(block), block, null)
    };

    public static VacationFractionationBlock BlockFromDb(string value) => value switch
    {
        "Fijo7" => VacationFractionationBlock.Fixed7,
        "Fijo8" => VacationFractionationBlock.Fixed8,
        "Flexible" => VacationFractionationBlock.Flexible,
        "NoResuelta" => VacationFractionationBlock.Unclassified,
        _ => throw new InvalidOperationException($"Bloque persistido desconocido: {value}.")
    };

    public static string AttributionToDb(VacationFractionationAttribution attribution) => attribution switch
    {
        VacationFractionationAttribution.Inferred => "Inferida",
        VacationFractionationAttribution.Confirmed => "Confirmada",
        VacationFractionationAttribution.Unresolved => "NoResuelta",
        _ => throw new ArgumentOutOfRangeException(nameof(attribution), attribution, null)
    };

    public static VacationFractionationAttribution AttributionFromDb(string value) => value switch
    {
        "Inferida" => VacationFractionationAttribution.Inferred,
        "Confirmada" => VacationFractionationAttribution.Confirmed,
        "NoResuelta" => VacationFractionationAttribution.Unresolved,
        _ => throw new InvalidOperationException($"Atribución persistida desconocida: {value}.")
    };
}

/// <summary>Política adoptada explícitamente. No se deriva de un diagnóstico temporal.</summary>
public sealed record VacationFractionationPersistedPolicy(
    int EmployeeId,
    string VinculoLaboralId,
    string EarningPeriodId,
    VacationFractionationPolicy Policy,
    string PolicyVersion,
    decimal? SpecialEntitlement,
    DateTime AdoptedAt,
    string Reason,
    string Origin,
    int? ResponsibleEmployeeId,
    string? ResponsibleEmail,
    DateTime? ModifiedAt,
    int? ModifiedByEmployeeId,
    string? ModifiedByEmail);

public sealed record VacationFractionationPolicyAdoptionRequest(
    int EmployeeId,
    string VinculoLaboralId,
    string EarningPeriodId,
    VacationFractionationPolicy Policy,
    string PolicyVersion,
    decimal? SpecialEntitlement,
    string Reason,
    string Origin,
    int? ResponsibleEmployeeId,
    string? ResponsibleEmail);

public enum VacationFractionationPolicyAdoptionStatus
{
    Created,
    Updated,
    AlreadyAdopted
}

public sealed record VacationFractionationPolicyAdoptionResult(
    VacationFractionationPolicyAdoptionStatus Status,
    VacationFractionationPersistedPolicy Policy);

public sealed record VacationFractionationAutomaticAdoptionResult(
    string EarningPeriodId,
    string Status,
    string Detail);

/// <summary>Atribución funcional persistida; no representa un movimiento contable.</summary>
public sealed record VacationFractionationPersistedAttribution(
    long AttributionId,
    int EmployeeId,
    string VinculoLaboralId,
    string EarningPeriodId,
    string OriginType,
    int OriginId,
    VacationFractionationBlock Block,
    decimal Days,
    VacationFractionationAttribution Attribution,
    string? EvidenceJson,
    int? CreatedByEmployeeId,
    string? CreatedByEmail,
    DateTime? ModifiedAt,
    int? ModifiedByEmployeeId,
    string? ModifiedByEmail);

public sealed record VacationFractionationAttributionWriteRequest(
    int EmployeeId,
    string VinculoLaboralId,
    string EarningPeriodId,
    string OriginType,
    int OriginId,
    VacationFractionationBlock Block,
    decimal Days,
    VacationFractionationAttribution Attribution,
    string? EvidenceJson,
    int? ActorEmployeeId,
    string? ActorEmail);

public enum VacationFractionationAttributionWriteStatus
{
    Created,
    Updated,
    Unchanged
}

public sealed record VacationFractionationAttributionWriteResult(
    VacationFractionationAttributionWriteStatus Status,
    VacationFractionationPersistedAttribution Attribution);
