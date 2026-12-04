using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

/// <summary>
/// Datos del cierre exacto de un período anual. <c>RecognizedRights</c> (P) son los derechos ya
/// reconocidos (devengos provisionales y truncas, sin netear goces); <c>ConsumedDays</c> (C) es el
/// goce ya contabilizado; <c>TargetRight</c> (T) es el derecho objetivo corroborado.
/// </summary>
public sealed record VacationEarningCloseInput(
    string VinculoLaboralId,
    string EarningPeriodId,
    string Period,
    decimal TargetRight,
    decimal RecognizedRights,
    decimal ConsumedDays,
    DateOnly ClosureDate,
    string RuleVersion = "v1");

/// <summary>
/// Plan de cierre sin duplicar derechos: publica solo el residual <c>max(0, T − P)</c>,
/// reclasifica <c>max(0, P − C)</c> de Truncas a Legales con piernas opuestas y, si
/// <c>C &gt; P</c>, expone el exceso como adelanto sin crear otro movimiento.
/// </summary>
public sealed record VacationEarningClosePlan(
    VacationEarningCloseInput Input,
    decimal ResidualCredit,
    decimal TruncasToLegales,
    decimal AdvancedExcess,
    bool RequiresReview,
    IReadOnlyList<VacationLedgerDraftLeg> Legs)
{
    /// <summary>Total de derechos reconocidos después del cierre (debe ser igual a T).</summary>
    public decimal TotalRecognizedAfter => Input.RecognizedRights + ResidualCredit;

    /// <summary>Saldo pendiente después del cierre (T − C), nunca negativo.</summary>
    public decimal PendingAfter => Math.Max(0m, Input.TargetRight - Input.ConsumedDays);
}

public static class VacationEarningClosePlanner
{
    private const decimal Tolerance = 0.01m;

    public static VacationEarningClosePlan Plan(VacationEarningCloseInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.TargetRight < 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "El derecho objetivo no puede ser negativo.");
        if (input.RecognizedRights < 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Los derechos reconocidos no pueden ser negativos.");
        if (input.ConsumedDays < 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "El goce contabilizado no puede ser negativo.");

        // P > T: no se cierra automáticamente ni se borra el exceso.
        if (input.RecognizedRights > input.TargetRight + Tolerance)
        {
            return new VacationEarningClosePlan(
                input,
                ResidualCredit: 0m,
                TruncasToLegales: 0m,
                AdvancedExcess: Math.Max(0m, input.ConsumedDays - input.RecognizedRights),
                RequiresReview: true,
                Legs: []);
        }

        var residual = Round(Math.Max(0m, input.TargetRight - input.RecognizedRights));
        var reclass = Round(Math.Max(0m, input.RecognizedRights - input.ConsumedDays));
        var advanced = Round(Math.Max(0m, input.ConsumedDays - input.RecognizedRights));

        var legs = new List<VacationLedgerDraftLeg>();
        var key = $"Accrual:{input.VinculoLaboralId}:{input.EarningPeriodId}:{input.RuleVersion}";

        if (residual > 0m)
        {
            legs.Add(new VacationLedgerDraftLeg(
                VacationMovementType.Devengo,
                VacationMovementBag.Legales,
                input.Period,
                residual,
                PostingKey: key));
        }

        if (reclass > 0m)
        {
            var closingKey = $"Closing:{input.VinculoLaboralId}:{input.EarningPeriodId}:{input.RuleVersion}:truncas";
            legs.Add(new VacationLedgerDraftLeg(
                VacationMovementType.Traspaso,
                VacationMovementBag.Truncas,
                input.Period,
                -reclass,
                PostingKey: $"{closingKey}:out"));
            legs.Add(new VacationLedgerDraftLeg(
                VacationMovementType.Traspaso,
                VacationMovementBag.Legales,
                input.Period,
                reclass,
                PostingKey: $"{closingKey}:in"));
        }

        return new VacationEarningClosePlan(
            input,
            residual,
            reclass,
            advanced,
            RequiresReview: false,
            legs);
    }

    private static decimal Round(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}

/// <summary>
/// Plan de convenio AC-VN. No crea derechos ni devuelve consumos pasados: solo rescata días
/// documentados y no consumidos con una transferencia de suma cero desde el período de origen.
/// </summary>
public sealed record VacationConventionPlan(
    decimal RescuedDays,
    IReadOnlyList<VacationLedgerDraftLeg> Legs);

public static class VacationConventionPlanner
{
    public static VacationConventionPlan Plan(VacationConvention convention)
    {
        ArgumentNullException.ThrowIfNull(convention);

        var rescued = decimal.Round(
            Math.Max(0m, Math.Min(convention.DocumentedDays, convention.AvailableNonConsumedDays)),
            2,
            MidpointRounding.AwayFromZero);

        if (rescued == 0m) return new VacationConventionPlan(0m, []);

        var key = $"Convention:{convention.VinculoLaboralId ?? convention.EmployeeId.ToString()}:{convention.OriginPeriod}";

        return new VacationConventionPlan(
            rescued,
            [
                new VacationLedgerDraftLeg(
                    VacationMovementType.Traspaso,
                    VacationMovementBag.Legales,
                    convention.OriginPeriod,
                    -rescued,
                    PostingKey: $"{key}:out"),
                new VacationLedgerDraftLeg(
                    VacationMovementType.Traspaso,
                    VacationMovementBag.LegalesVencidasAcumuladas,
                    convention.OriginPeriod,
                    rescued,
                    PostingKey: $"{key}:in"),
            ]);
    }
}
