using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Mpav;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations.Mpav;

/// <summary>Consultas MPAV de solo lectura compuestas sobre disponibilidad C4 y fraccionamiento existente.</summary>
public sealed class MpavAdvisorService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    VacationFractionationService fractionation,
    VacationPlanningAvailabilityService availability,
    IVacationTeamService team) : IMpavAdvisorService
{
    public async Task<MpavPeriodDiagnosis?> DiagnoseAsync(MpavAdviceRequest request, CancellationToken cancellationToken = default)
    {
        if (!await IsAuthorizedAsync(request, cancellationToken)) return null;
        var diagnostic = await FindDiagnosticAsync(request, cancellationToken);
        return diagnostic is null ? null : await ToDiagnosisAsync(diagnostic, request.AsOf, cancellationToken);
    }

    public async Task<MpavMonthlyAdvice?> RecommendMonthlyAsync(MpavAdviceRequest request, CancellationToken cancellationToken = default)
    {
        var diagnosis = await DiagnoseAsync(request, cancellationToken);
        if (diagnosis is null) return null;
        var month = request.SelectedMonth ?? new DateOnly(request.AsOf.Year, request.AsOf.Month, 1);
        month = new DateOnly(month.Year, month.Month, 1);
        var expiry = diagnosis.ExpiryDate;
        var months = expiry is null || expiry.Value < month ? 0
            : (expiry.Value.Year - month.Year) * 12 + expiry.Value.Month - month.Month + 1;
        var pace = months <= 0 ? diagnosis.DaysToCoverBeforeExpiry
            : decimal.Round(diagnosis.DaysToCoverBeforeExpiry / months, 2, MidpointRounding.AwayFromZero);
        var period = await FindDiagnosticAsync(request, cancellationToken);
        if (period is null || months <= 0 || diagnosis.DaysToCoverBeforeExpiry <= 0m ||
            (diagnosis.ExpiryDate is { } maxDate && (maxDate < request.AsOf || maxDate < month)))
            return new(diagnosis, pace, 0, [], "No hay días elegibles por cubrir antes del vencimiento en el mes consultado.", ["La recomendación es referencial y no limita el guardado."],
                IsPotentiallyCompatible: false);

        var candidates = new List<MpavQuantityAlternative>();
        for (var days = 1; days <= period.ExecutableDaysAvailable; days++)
        {
            var candidate = VacationFractionationEngine.Simulate(period, days);
            if (candidate.HasValidDistribution)
                candidates.Add(new(days, Math.Abs(days - pace), candidate.ValidDistributions));
        }
        var selected = candidates.OrderBy(candidate => candidate.DifferenceFromPace)
            .ThenBy(candidate => candidate.Days).FirstOrDefault();
        var reason = selected is null
            ? $"El ritmo de referencia es {pace:0.##} días, pero el motor no encuentra una distribución entera válida con la capacidad actual. Esto requiere revisión; no demuestra imposibilidad futura."
            : $"Se proponen {selected.Days} día(s), la cantidad válida más cercana al ritmo referencial de {pace:0.##}. El motor conserva todas las distribuciones válidas para comparar la capacidad que dejaría cada una.";
        return new(diagnosis, pace, selected?.Days ?? 0, selected?.Distributions ?? [], reason,
            ["El ritmo no es un mínimo ni un máximo.", "La recomendación no reserva capacidad ni bloquea una planificación válida.", "Sin fechas concretas, las alternativas son potencialmente compatibles; no están validadas para un rango real."],
            candidates.OrderBy(candidate => candidate.DifferenceFromPace).ThenBy(candidate => candidate.Days).ToList(),
            DatesValidated: false,
            IsPotentiallyCompatible: selected is not null,
            RemainingCapacity: selected?.Distributions.SelectMany(distribution => RemainingCapacity(period, distribution)).ToList() ?? []);
    }

    public async Task<MpavScenarioResult?> EvaluateAsync(MpavScenarioRequest request, CancellationToken cancellationToken = default)
    {
        var context = request.Context;
        var before = await DiagnoseAsync(context, cancellationToken);
        if (before is null) return null;
        var diagnostic = await FindDiagnosticAsync(context, cancellationToken);
        if (diagnostic is null) return null;
        var days = Math.Max(0, request.Days);
        var datesProvided = request.StartDate.HasValue && request.EndDate.HasValue;
        var simulation = days == 0 ? null : VacationFractionationEngine.Simulate(diagnostic, days);
        var alternatives = simulation?.ValidDistributions ?? [];
        string? temporalRejection = null;
        IReadOnlyList<string> temporalContext = [];
        if (request.StartDate.HasValue != request.EndDate.HasValue)
            alternatives = [];
        if (days > 0 && request.StartDate is { } start && request.EndDate is { } end)
        {
            if (end < start || end.DayNumber - start.DayNumber + 1 != days)
            {
                alternatives = [];
            }
            else
            {
                var dateSimulation = await availability.SimulateAsync(context.EmployeeId, start, end,
                    context.AsOf, context.ExcludePlanId is { } planId ? [planId] : null, cancellationToken);
                if (dateSimulation.TemporalAssessment is { IsAllowed: false } temporalAssessment)
                    temporalRejection = temporalAssessment.Message;
                temporalContext = dateSimulation.TemporalAssessment?.ContextMessages ?? [];
                var earningPeriod = context.EarningPeriodId;
                var dateAlternatives = dateSimulation.Alternatives.Where(alternative =>
                    alternative.Legs.All(leg => string.Equals(leg.EarningPeriodId, earningPeriod, StringComparison.OrdinalIgnoreCase))
                    && alternative.Legs.Sum(leg => leg.Days) == days).ToList();
                alternatives = alternatives.Where(periodOption => dateAlternatives.Any(dateOption =>
                    periodOption.Legs.Select(leg => (leg.Block, leg.Days))
                        .SequenceEqual(dateOption.Legs.Select(leg => (leg.Block, leg.Days))))).ToList();
            }
        }
        if (request.SelectedBlock is { } selected)
            alternatives = alternatives.Where(option => option.Legs.All(leg => leg.Block == selected)).ToList();
        if (request.SelectedAllocation is { } allocation)
            alternatives = alternatives.Where(option => option.Legs
                .Select(leg => (leg.Block, leg.Days, leg.FromDay, leg.ToDay))
                .SequenceEqual(allocation.Select(leg => (leg.Block, leg.Days, leg.FromDay, leg.ToDay)))).ToList();
        var valid = days == 0 || alternatives.Count > 0;
        var after = Math.Max(0m, before.DaysToCoverBeforeExpiry - days);
        var month = context.SelectedMonth ?? new DateOnly(context.AsOf.Year, context.AsOf.Month, 1);
        var monthsAfter = before.ExpiryDate is not { } expiry || expiry < month ? 0
            : Math.Max(0, (expiry.Year - month.Year) * 12 + expiry.Month - month.Month);
        var pace = monthsAfter == 0 ? after : decimal.Round(after / monthsAfter, 2, MidpointRounding.AwayFromZero);
        decimal BlockRemaining(VacationFractionationBlockState state, VacationFractionationDistribution distribution) =>
            Math.Max(0m, state.Pending - distribution.Legs.Where(leg => leg.Block == state.Block).Sum(leg => leg.Days));
        var capacityByAlternative = alternatives.Select(distribution => new MpavDistributionConsequence(
            distribution,
            BlockRemaining(diagnostic.Fixed7, distribution),
            BlockRemaining(diagnostic.Fixed8, distribution),
            BlockRemaining(diagnostic.Flexible, distribution))).ToList();
        var uncovered = after;
        var consequence = monthsAfter == 0
            ? $"Quedarían {after:0.####} días por cubrir antes del vencimiento; no hay meses posteriores para calcular un ritmo."
            : $"Quedarían {after:0.####} días por cubrir y el ritmo posterior sería {pace:0.##} días por mes durante {monthsAfter} mes(es).";
        if (temporalContext.Count > 0)
            consequence = $"{consequence} {string.Join(" ", temporalContext)}";
        decimal? fixed7After = days == 0 ? diagnostic.Fixed7.Pending : capacityByAlternative.Count == 1 ? capacityByAlternative[0].Fixed7Remaining : null;
        decimal? fixed8After = days == 0 ? diagnostic.Fixed8.Pending : capacityByAlternative.Count == 1 ? capacityByAlternative[0].Fixed8Remaining : null;
        decimal? flexibleAfter = days == 0 ? diagnostic.Flexible.Pending : capacityByAlternative.Count == 1 ? capacityByAlternative[0].FlexibleRemaining : null;
        return new(before, days, after, pace, monthsAfter,
            fixed7After, fixed8After, flexibleAfter, uncovered, valid,
            alternatives, consequence,
            valid ? [] : [temporalRejection ?? simulation?.RejectionReason ?? "La distribución seleccionada no es válida."],
            DatesValidated: datesProvided && valid,
            IsPotentiallyCompatible: valid,
            CapacityByAlternative: capacityByAlternative);
    }

    private async Task<bool> IsAuthorizedAsync(MpavAdviceRequest request, CancellationToken cancellationToken) =>
        request.EmployeeId > 0 && request.BossEmployeeId > 0
        && (request.Unrestricted || await team.IsInScopeAsync(request.BossEmployeeId, request.EmployeeId, cancellationToken));

    private Task<VacationFractionationDiagnostic?> FindDiagnosticAsync(MpavAdviceRequest request, CancellationToken cancellationToken) =>
        fractionation.FindAsync(request.EmployeeId, request.EarningPeriodId, request.VinculoLaboralId,
            request.AsOf, excludePlanId: request.ExcludePlanId, cancellationToken: cancellationToken);

    private async Task<MpavPeriodDiagnosis> ToDiagnosisAsync(VacationFractionationDiagnostic item, DateOnly asOf, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var expiry = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == item.EmployeeId
                && row.VinculoLaboralId == item.VinculoLaboralId
                && row.EarningPeriodId == item.EarningPeriodId
                && row.BagType == VacationLedgerCategory.Legales)
            .Where(row => row.MaxUseDate != null)
            .Select(row => row.MaxUseDate)
            .MinAsync(cancellationToken);
        if (expiry is null)
        {
            expiry = await db.LedgerFinales.AsNoTracking()
                .Where(row => row.EmployeeId == item.EmployeeId
                    && row.VinculoLaboralId == item.VinculoLaboralId
                    && row.EarningPeriodId == item.EarningPeriodId
                    && row.MaxUseDate != null)
                .Select(row => row.MaxUseDate)
                .MinAsync(cancellationToken);
        }
        var daysToExpiry = expiry is { } date ? Math.Max(0, date.DayNumber - asOf.DayNumber) : 0;
        var usefulMonths = expiry is { } limit && limit >= asOf
            ? (limit.Year - asOf.Year) * 12 + limit.Month - asOf.Month + 1 : 0;
        var outstanding = Math.Max(0m, item.PlanifiableBalance - item.EffectiveCommitments);
        var covered = outstanding <= 0m;
        var proximity = covered ? "COBERTURA_COMPLETA"
            : expiry is { } expiredOn && expiredOn < asOf ? "VENCIDO"
            : usefulMonths <= 1 ? "VENCIMIENTO_PROXIMO"
            : usefulMonths <= 3 ? "REQUIERE_ATENCION"
            : usefulMonths <= 6 ? "CONVIENE_PLANIFICAR" : "SIN_PRESION_INMEDIATA";
        var reason = covered ? "No hay saldo planificable pendiente de cobertura."
            : $"{item.PlanifiableBalance:0.####} días planificables y {usefulMonths} mes(es) calendario hasta la fecha máxima de uso.";
        var pace = usefulMonths <= 0 ? outstanding : decimal.Round(outstanding / usefulMonths, 2, MidpointRounding.AwayFromZero);
        var pressureCode = covered ? "COVERED" : item.AuthorizedAvailability <= 0m ? "CAPACITY_REVIEW" : "REQUIRED_PACE";
        var pressureSummary = covered ? "El período está cubierto."
            : item.AuthorizedAvailability <= 0m
                ? $"Quedan {outstanding:0.####} días por cubrir; la capacidad efectiva actual es cero y se requiere revisar evidencia o compromisos. No se concluye imposibilidad futura."
                : $"Quedan {outstanding:0.####} días por cubrir, con un ritmo referencial de {pace:0.##} por mes y {item.AuthorizedAvailability:0.####} días de capacidad efectiva actual.";
        var factors = new[]
        {
            new MpavAdviceFactor("UNCOVERED_DAYS", outstanding, "days", "Saldo planificable menos compromisos efectivos."),
            new MpavAdviceFactor("USEFUL_MONTHS", usefulMonths, "months", "Meses calendario inclusivos hasta la fecha máxima de uso."),
            new MpavAdviceFactor("REFERENCE_PACE", pace, "days/month", "Días pendientes divididos entre meses útiles; referencia, no regla."),
            new MpavAdviceFactor("COMMITMENTS", item.EffectiveCommitments, "days", "Reservas y planificaciones reconocidas por el diagnóstico del motor."),
            new MpavAdviceFactor("EFFECTIVE_CAPACITY", item.AuthorizedAvailability, "days", "Disponibilidad autorizada actual del motor existente."),
            new MpavAdviceFactor("FIXED_7_PENDING", item.Fixed7.Pending, "days", "Capacidad pendiente en el bloque fijo de 7 días."),
            new MpavAdviceFactor("FIXED_8_PENDING", item.Fixed8.Pending, "days", "Capacidad pendiente en el bloque fijo de 8 días."),
            new MpavAdviceFactor("FLEXIBLE_PENDING", item.Flexible.Pending, "days", "Capacidad pendiente en el bloque flexible.")
        };
        return new(item.EmployeeId, item.VinculoLaboralId, item.EarningPeriodId, item.Period, asOf,
            expiry, daysToExpiry, usefulMonths, item.AccountingPendingBalance, item.AuthorizedAvailability,
            outstanding, item.EffectiveCommitments,
            item.Policy, item.Fixed7.Pending, item.Fixed8.Pending,
            item.Flexible.Pending, item.IsAvailableForPlanning, proximity, reason, pace, pressureCode, pressureSummary, factors, item.Issues);
    }

    private static IReadOnlyList<MpavAdviceFactor> RemainingCapacity(
        VacationFractionationDiagnostic diagnostic, VacationFractionationDistribution distribution)
    {
        decimal Pending(VacationFractionationBlock block) => block switch
        {
            VacationFractionationBlock.Fixed7 => diagnostic.Fixed7.Pending,
            VacationFractionationBlock.Fixed8 => diagnostic.Fixed8.Pending,
            _ => diagnostic.Flexible.Pending
        };
        return Enum.GetValues<VacationFractionationBlock>().Where(block => block != VacationFractionationBlock.Unclassified)
            .Select(block => new MpavAdviceFactor($"{block.ToString().ToUpperInvariant()}_REMAINING",
                Math.Max(0m, Pending(block) - distribution.Legs.Where(leg => leg.Block == block).Sum(leg => leg.Days)),
                "days", $"Alternativa {distribution.Rationale}: capacidad restante en {block}."))
            .ToList();
    }
}
