using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

/// <summary>
/// Estado de una política vacacional frente al derecho anual nominal. Las políticas confirmadas
/// tienen un derecho nominal utilizable; las pendientes solo aportan un valor propuesto para
/// revisión y nunca deben aplicarse de forma silenciosa.
/// </summary>
public enum VacationPolicyStatus
{
    /// <summary>Política validada: su derecho anual nominal es utilizable.</summary>
    Confirmed,

    /// <summary>Política identificada pero pendiente de confirmación por negocio.</summary>
    PendingReview,

    /// <summary>Bolsa histórica (por ejemplo legales vencidas) que no otorga derecho anual nuevo.</summary>
    NotAnnual,

    /// <summary>Bolsa independiente (por ejemplo días administrativos) ajena al derecho anual ordinario.</summary>
    Administrative,

    /// <summary>Definición no reconocida por el catálogo.</summary>
    Unknown,

    /// <summary>No hay evidencia de política; solo existe un valor heredado sin verificar.</summary>
    Unverified,

    /// <summary>Más de una política ordinaria distinta en el mismo periodo.</summary>
    Ambiguous
}

/// <summary>
/// Resultado de resolver la política vacacional desde la evidencia de Buk. Separa explícitamente
/// el derecho anual nominal de la política del derecho efectivamente consolidado del periodo.
/// </summary>
public sealed record VacationPolicyResolution(
    int? DefinitionId,
    string? Code,
    string? Name,
    decimal? NominalAnnualDays,
    decimal? ProposedAnnualDays,
    VacationPolicyStatus Status,
    bool IsAnnualOrdinary,
    string? ReviewReason,
    /// <summary>
    /// Valor persistido en <c>Empleados.DiasVacacionesAnuales</c> cuando no existe una política
    /// confirmada. Es solo informativo: nunca debe tratarse como derecho nominal confirmado.
    /// </summary>
    decimal? InheritedAnnualDays = null)
{
    public bool IsConfirmed => Status == VacationPolicyStatus.Confirmed;

    public bool RequiresReview =>
        Status is VacationPolicyStatus.PendingReview
            or VacationPolicyStatus.Unknown
            or VacationPolicyStatus.Unverified
            or VacationPolicyStatus.Ambiguous;

    public static VacationPolicyResolution Unresolved(
        int? definitionId,
        string? code,
        string? name,
        string reason) =>
        new(definitionId, code, name, null, null, VacationPolicyStatus.Unknown, false, reason);
}

/// <summary>
/// Resuelve la política vacacional aplicable usando la evidencia de Buk
/// (<c>Vacaciones_ApiBuk</c>) y el catálogo <c>Vacaciones_Definitions</c>. Nunca infiere la
/// política desde el contrato o la jornada, y nunca cae silenciosamente al derecho General.
/// </summary>
public static class VacationPolicyResolver
{
    private sealed record Rule(
        decimal? NominalAnnualDays,
        decimal? ProposedAnnualDays,
        VacationPolicyStatus Status,
        bool IsAnnualOrdinary);

    private static readonly Dictionary<int, Rule> RulesById = new()
    {
        [8] = new(30m, null, VacationPolicyStatus.Confirmed, true),
        [9] = new(null, 15m, VacationPolicyStatus.PendingReview, true),
        [10] = new(null, 6m, VacationPolicyStatus.PendingReview, true),
        [11] = new(null, null, VacationPolicyStatus.Administrative, false),
        [12] = new(6m, null, VacationPolicyStatus.Confirmed, true),
        [13] = new(null, null, VacationPolicyStatus.PendingReview, true),
        [VacationDefinition.DefinicionLegalesVencidasId] =
            new(null, null, VacationPolicyStatus.NotAnnual, false)
    };

    private static readonly Dictionary<string, Rule> RulesByCode = new(StringComparer.OrdinalIgnoreCase)
    {
        ["general"] = RulesById[8],
        ["mype_practica"] = RulesById[9],
        ["tiempo_parcial"] = RulesById[10],
        ["dias_administrativos"] = RulesById[11],
        ["tiempo_parcial_ibr_peru_s_a"] = RulesById[12],
        ["tiempo_parcial_way_peru_s_a_c"] = RulesById[13],
        ["politica_legales_vencidas"] = RulesById[VacationDefinition.DefinicionLegalesVencidasId]
    };

    /// <summary>Resuelve una definición del catálogo, con respaldo por id cuando el código falta.</summary>
    public static VacationPolicyResolution ResolveDefinition(
        VacationDefinition? definition,
        int? definitionId)
    {
        var id = definition?.DefinitionId ?? definitionId;
        var code = definition?.Code;
        var name = definition?.Name;
        var rule = FindRule(definition, id);

        if (rule is null)
        {
            return VacationPolicyResolution.Unresolved(
                id,
                code,
                name,
                $"Definición vacacional {(id is { } value ? $"#{value}" : "(sin id)")} no reconocida; requiere revisión.");
        }

        return new VacationPolicyResolution(
            id,
            code,
            name,
            rule.NominalAnnualDays,
            rule.ProposedAnnualDays,
            rule.Status,
            rule.IsAnnualOrdinary,
            rule.Status switch
            {
                VacationPolicyStatus.PendingReview =>
                    "Política identificada pero pendiente de confirmación; no se aplica automáticamente.",
                VacationPolicyStatus.NotAnnual =>
                    "Bolsa histórica que no otorga derecho anual nuevo.",
                VacationPolicyStatus.Administrative =>
                    "Bolsa independiente ajena al derecho anual ordinario.",
                _ => null
            });
    }

    /// <summary>
    /// Resuelve la política de un periodo laboral concreto (por inicio de periodo). Permite que un
    /// cambio contractual posterior no reinterprete derechos históricos.
    /// </summary>
    public static VacationPolicyResolution ResolveForPeriod(
        IEnumerable<VacationApiBuk> periods,
        IReadOnlyDictionary<int, VacationDefinition> definitions,
        DateOnly periodStart)
    {
        var rows = periods
            .Where(row => row.PeriodStartDate == periodStart && IsPolicyEvidence(row))
            .ToList();

        return ResolveRows(rows, definitions, $"periodo {periodStart:yyyy-MM-dd}");
    }

    /// <summary>
    /// Resuelve la política vigente tomando la evidencia ordinaria más reciente hasta
    /// <paramref name="asOf"/>. Las bolsas no anuales (vencidas/administrativas) no sustituyen la
    /// política ordinaria; una definición desconocida sí se reporta para revisión. Cuando se indica
    /// <paramref name="vinculoStart"/>, la evidencia anterior a ese vínculo se ignora para no
    /// mezclar políticas de reingresos distintos.
    /// </summary>
    public static VacationPolicyResolution ResolveCurrent(
        IEnumerable<VacationApiBuk> periods,
        IReadOnlyDictionary<int, VacationDefinition> definitions,
        DateOnly asOf,
        DateOnly? vinculoStart = null,
        decimal? storedAnnualDays = null)
    {
        var candidates = periods
            .Where(row => row.PeriodStartDate <= asOf
                          && (vinculoStart is null || row.PeriodStartDate >= vinculoStart)
                          && IsPolicyEvidence(row))
            .ToList();

        if (candidates.Count == 0)
        {
            return storedAnnualDays is null
                ? VacationPolicyResolution.Unresolved(
                    null,
                    null,
                    null,
                    vinculoStart is null
                        ? "Sin evidencia de política vacacional en Vacaciones_ApiBuk."
                        : "Sin evidencia de política vacacional para el vínculo vigente.")
                : new VacationPolicyResolution(
                    null,
                    null,
                    null,
                    null,
                    null,
                    VacationPolicyStatus.Unverified,
                    false,
                    "Valor heredado no verificado: no existe evidencia de política vacacional.",
                    storedAnnualDays);
        }

        foreach (var start in candidates
                     .Select(row => row.PeriodStartDate)
                     .Distinct()
                     .OrderByDescending(date => date))
        {
            var resolution = ResolveForPeriod(candidates, definitions, start);

            // Vencidas y administrativas no sustituyen la política ordinaria: se busca el periodo
            // ordinario anterior. Una definición desconocida sí se devuelve para revisión.
            if (resolution.Status is VacationPolicyStatus.NotAnnual
                or VacationPolicyStatus.Administrative)
            {
                continue;
            }

            return resolution with { InheritedAnnualDays = storedAnnualDays };
        }

        return VacationPolicyResolution.Unresolved(
            null,
            null,
            null,
            "No se encontró una política vacacional anual ordinaria vigente.")
            with
            { InheritedAnnualDays = storedAnnualDays };
    }

    private static VacationPolicyResolution ResolveRows(
        IReadOnlyCollection<VacationApiBuk> rows,
        IReadOnlyDictionary<int, VacationDefinition> definitions,
        string scope)
    {
        if (rows.Count == 0)
        {
            return VacationPolicyResolution.Unresolved(
                null,
                null,
                null,
                $"Sin evidencia de política vacacional para {scope}.");
        }

        var resolutions = rows
            .GroupBy(row => row.VacationDefinitionId)
            .Select(group => ResolveDefinition(
                group.Key is { } id ? definitions.GetValueOrDefault(id) : null,
                group.Key))
            .ToList();

        var ordinary = resolutions.Where(item => item.IsAnnualOrdinary).ToList();
        if (ordinary.Count == 0)
        {
            // Se conserva la primera resolución no anual (vencida/administrativa) para que quien
            // consuma el resultado sepa que existe evidencia, pero no hay derecho anual ordinario.
            return resolutions[0];
        }

        var distinct = ordinary
            .GroupBy(item => item.DefinitionId)
            .Select(group => group.First())
            .ToList();

        if (distinct.Count == 1) return distinct[0];

        var detail = string.Join(", ", distinct.Select(item =>
            item.Code ?? item.DefinitionId?.ToString() ?? "(sin id)"));
        return new VacationPolicyResolution(
            null,
            null,
            null,
            null,
            null,
            VacationPolicyStatus.Ambiguous,
            false,
            $"Varias políticas ordinarias en {scope}: {detail}. Requiere revisión.");
    }

    /// <summary>
    /// Indica si una fila de <c>Vacaciones_ApiBuk</c> puede aportar evidencia de política.
    /// Un devengo proporcional de cero días sigue siendo evidencia válida de la definición.
    /// </summary>
    public static bool HasPolicyEvidence(VacationApiBuk row) => IsPolicyEvidence(row);

    private static bool IsPolicyEvidence(VacationApiBuk row) =>
        // La política nominal se puede inferir de un devengo proporcional (primer año del
        // colaborador), incluso si EarnedDays = 0. El carácter proporcional/no proporcional solo
        // se usa después para el derecho consolidado, nunca para calcular el nominal desde EarnedDays.
        !row.Compensated
        && (row.EarnedDays > 0m || row.VacationDefinitionId is not null);

    private static Rule? FindRule(VacationDefinition? definition, int? definitionId)
    {
        var code = definition?.Code?.Trim();
        if (!string.IsNullOrWhiteSpace(code) && RulesByCode.TryGetValue(code, out var byCode))
            return byCode;

        if (definition?.EsVencidasPorBuk == true)
            return RulesById[VacationDefinition.DefinicionLegalesVencidasId];

        if (definition?.EsNoVencible == true)
            return RulesById[11];

        if (definitionId is { } id && RulesById.TryGetValue(id, out var byId))
            return byId;

        if (definition is not null && ContainsVencida(definition.Name))
            return RulesById[VacationDefinition.DefinicionLegalesVencidasId];

        return null;
    }

    private static bool ContainsVencida(string? value) =>
        value is not null && value.Contains("vencida", StringComparison.OrdinalIgnoreCase);
}
