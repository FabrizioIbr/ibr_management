using System.Globalization;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Web.Components.Portals;

namespace Ibr.Web.Components.Portals.ControlVacaciones;

/// <summary>Vista del Centro de Planificación. Todo dato de negocio llega calculado.</summary>
public sealed record CentroPlanificacionVm(
    int EmployeeId,
    string EmployeeName,
    string BossName,
    string PeriodLabel,
    string Policy,
    string Mode,
    decimal SaldoTotal,
    decimal PorPlanificar,
    decimal EnRiesgo,
    decimal DiasPlanificadosLocal,
    decimal DiasSolicitadosBuk,
    DateOnly? CriticalDate,
    decimal Consumido,
    decimal Disponible,
    decimal AdelantoDias,
    bool HasAdelanto,
    IReadOnlyList<MesPlanVm> Months,
    IReadOnlyList<BloquePlanVm> Blocks,
    IReadOnlyList<BolsaPlanVm> Bags,
    IReadOnlyList<EscenarioVm> Scenarios,
    IReadOnlyList<AdvertenciaVm> Warnings,
    bool CanEdit,
    string Priority,
    bool RegularizacionLibre,
    string? DataWarning);

public sealed record MesPlanVm(
    int Year,
    int Month,
    string Label,
    decimal RiskDays,
    decimal SaldoProyectado,
    decimal BloqueObligatorio,
    decimal Eleccion,
    bool Libre,
    bool Protegido,
    bool Viable,
    bool IsCurrent,
    string? Motivo);

public sealed record BloquePlanVm(
    int Id,
    int? PlanId,
    int? VacationId,
    string Kind,
    string Label,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days,
    IReadOnlyList<string> Bags,
    bool IsAdelanto,
    string? InvalidReason);

public sealed record BolsaPlanVm(
    string Kind,
    string Label,
    int Order,
    decimal Total,
    decimal Consumed,
    decimal Available,
    decimal Lost,
    DateOnly? Expires,
    string Explanation)
{
    public int Percent => Total <= 0 ? 0 : (int)Math.Round(Math.Min(100m, Consumed / Total * 100m));
}

public sealed record EscenarioVm(
    string Id,
    string Label,
    DateOnly StartDate,
    decimal MandatoryDays,
    decimal ChoiceDays,
    decimal ProjectedBalance,
    string State,
    string StateTone,
    bool IsCurrent,
    bool Viable,
    string? Motivo,
    IReadOnlyList<ImpactoFilaVm> ImpactRows,
    RecomendacionVm Recommendation);

public sealed record ImpactoFilaVm(
    string Label,
    string Before,
    string After,
    string? Delta,
    string Tone);

public sealed record RecomendacionVm(
    string Code,
    string Severity,
    string Eyebrow,
    string Title,
    string Detail,
    string? DeltaText,
    string? CtaText,
    string? AlternativeText,
    bool RequiresJustification,
    IReadOnlyList<RecomendacionSecundariaVm> Secondary);

public sealed record RecomendacionSecundariaVm(
    string Title,
    string Detail,
    string? Action);

public sealed record AdvertenciaVm(
    string Level,
    string Code,
    string Text,
    bool RequiresJustification);

public sealed record HolguraToggleArgs(int Year, int Month, bool Protegido);

public sealed record BloqueEditArgs(int? PlanId, DateOnly StartDate, DateOnly EndDate);

public sealed record JustificacionResult(string Categoria, string Motivo);

public sealed class PlanningCenterPresenter(
    IVacationTeamService team,
    IVacationPlanningFacade facade,
    TimeProvider clock)
{
    public async Task<CentroPlanificacionVm?> LoadAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        var context = await team.GetPlanContextAsync(bossEmployeeId, employeeId, unrestricted, cancellationToken);
        if (context is null) return null;

        var matriz = await team.GetMatrizAsync(bossEmployeeId, unrestricted, cancellationToken);
        var row = matriz.Rows.FirstOrDefault(candidate => candidate.EmployeeId == employeeId);
        if (row is null) return null;

        var balances = await team.GetBalancesAsync(bossEmployeeId, unrestricted, cancellationToken);
        var balance = balances.FirstOrDefault(candidate => candidate.EmployeeId == employeeId);
        var today = clock.PeruToday();

        AvailabilityResponse? availability = null;
        PostponementResponse? postponement = null;
        string? dataWarning = null;
        try
        {
            availability = await facade.GetAvailabilityAsync(
                new AvailabilityRequest(bossEmployeeId, employeeId, unrestricted, today), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            dataWarning = "No se pudo leer la disponibilidad C4. Se muestra el contexto local.";
        }

        try
        {
            postponement = await facade.GetPostponementAsync(
                new PostponementRequest(bossEmployeeId, employeeId, unrestricted, 6, today), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            dataWarning ??= "No se pudo calcular la postergación. Se muestra el escenario actual.";
        }

        var scenarios = BuildScenarios(postponement);
        var baseScenario = scenarios.FirstOrDefault(scenario => scenario.IsCurrent) ?? scenarios.FirstOrDefault();
        var months = BuildMonths(matriz, row, scenarios, today);
        var blocks = BuildBlocks(row, context);

        // Desglose de la meta en días que AÚN faltan por descontar en Buk:
        // EnRiesgo = planificados local + solicitados (Buk) + sin planificar.
        var enRiesgo = row.DiasEnRiesgo;
        var planLocal = blocks.Where(block => block.Kind == "plan").Sum(block => block.Days);
        var solicitado = blocks.Where(block => block.Kind == "ejecutado").Sum(block => block.Days);
        if (planLocal > enRiesgo) planLocal = enRiesgo;
        if (solicitado > enRiesgo - planLocal) solicitado = Math.Max(0m, enRiesgo - planLocal);
        var porPlanificar = Math.Max(0m, enRiesgo - planLocal - solicitado);

        return new CentroPlanificacionVm(
            row.EmployeeId,
            row.FullName,
            balance?.BossName ?? "Jefe directo",
            row.LimitExpiration is { } limit ? $"Vence {VacationUi.Date(limit)}" : "Periodo actual",
            "CARRY",
            ModeLabel(row),
            row.SaldoTotalBuk,
            porPlanificar,
            enRiesgo,
            planLocal,
            solicitado,
            row.NextExpiration ?? row.LimitExpiration,
            row.CoberturaMeta,
            Math.Max(0m, row.SaldoTotalBuk - row.CoberturaMeta),
            PlanAdelanto(row, context),
            PlanAdelanto(row, context) > 0m,
            months,
            blocks,
            BuildBags(row, context),
            scenarios,
            BuildWarnings(row, baseScenario, dataWarning),
            true,
            row.Priority,
            row.DaysVencido + row.DiasAcumulados > 0m,
            dataWarning);
    }

    private static IReadOnlyList<MesPlanVm> BuildMonths(
        VacationMatrizDto matriz,
        VacationMatrizRowDto row,
        IReadOnlyList<EscenarioVm> scenarios,
        DateOnly today)
    {
        var months = new List<MesPlanVm>();
        foreach (var month in matriz.Months)
        {
            var risk = row.MonthlyRisks.FirstOrDefault(candidate =>
                candidate.Year == month.Year && candidate.Month == month.Month);
            var scenario = scenarios.FirstOrDefault(candidate => candidate.Label.StartsWith(month.Label, StringComparison.OrdinalIgnoreCase));
            months.Add(new MesPlanVm(
                month.Year,
                month.Month,
                month.Label,
                risk?.RemainingDays ?? 0m,
                scenario?.ProjectedBalance ?? 0m,
                scenario?.MandatoryDays ?? 0m,
                scenario?.ChoiceDays ?? 0m,
                (risk?.RemainingDays ?? 0m) <= 0m,
                false,
                scenario?.Viable ?? true,
                month.Year == today.Year && month.Month == today.Month,
                scenario?.Motivo));
        }

        return months;
    }

    private static IReadOnlyList<BloquePlanVm> BuildBlocks(VacationMatrizRowDto row, VacationPlanContextDto context) =>
        row.Blocks
            .OrderBy(block => block.StartDate)
            .Select(block =>
            {
                var kind = block.Kind switch
                {
                    "ejecutado" => "buk",
                    "consolidado" => "confirmado",
                    "gozado" => "gozado",
                    _ => "plan"
                };
                var allocations = block.Kind == "plan"
                    ? VacationPlanFifo.Project(context, block.CalendarDays)
                        .Where(allocation => allocation.Days > 0m)
                        .Select(allocation => $"{ShortBag(allocation.Kind)} {VacationUi.Days(allocation.Days)}")
                        .ToList()
                    : [];
                return new BloquePlanVm(
                    block.PlanId ?? block.VacationId ?? block.SegmentIndex,
                    block.PlanId,
                    block.VacationId,
                    kind,
                    KindLabel(kind),
                    block.FullStartDate ?? block.StartDate,
                    block.FullEndDate ?? block.EndDate,
                    block.CalendarDays,
                    allocations,
                    allocations.Any(item => item.StartsWith("Truncas", StringComparison.OrdinalIgnoreCase)),
                    null);
            })
            .ToList();

    private static IReadOnlyList<BolsaPlanVm> BuildBags(VacationMatrizRowDto row, VacationPlanContextDto context)
    {
        var allocations = VacationPlanFifo.Project(context, row.DaysPlanned)
            .GroupBy(allocation => allocation.Kind)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Days));

        var rows = new List<BolsaPlanVm>();

        Add("vencidas", "Vencidas", 1, b => b.Kind == "vencidas", "Se consumen primero porque vencen antes.");
        Add("acumuladas", "Acumuladas", 2, b => b.Kind == "acumuladas", "Se consumen después de las vencidas.");
        Add("legales", "Legales", 3, b => b.Kind is "por_vencer" or "alto" or "disponibles", "Son el saldo legal normal.");
        Add("truncas", "Truncas", 4, b => b.Kind == "truncas", "Si se usan, generan adelanto.");

        return rows;

        void Add(string kind, string label, int order, Func<VacationPlanBucketDto, bool> predicate, string explanation)
        {
            var matching = context.Buckets.Where(predicate).ToList();
            var total = matching.Sum(bucket => bucket.AvailableDays);
            var consumed = kind == "legales"
                ? allocations.GetValueOrDefault("por_vencer")
                  + allocations.GetValueOrDefault("alto")
                  + allocations.GetValueOrDefault("disponibles")
                : allocations.GetValueOrDefault(kind);
            var expires = matching
                .Where(bucket => bucket.Expiration is not null)
                .Select(bucket => bucket.Expiration)
                .Min();
            var lost = kind switch
            {
                "vencidas" => row.DaysVencido,
                "acumuladas" => row.DiasAcumulados,
                "legales" => row.DaysPorVencer + row.DaysAlerta,
                _ => 0m
            };
            rows.Add(new BolsaPlanVm(
                kind,
                label,
                order,
                total,
                Math.Min(total, consumed),
                Math.Max(0m, total - consumed),
                Math.Max(0m, lost - consumed),
                expires,
                explanation));
        }
    }

    private static IReadOnlyList<EscenarioVm> BuildScenarios(PostponementResponse? response)
    {
        if (response?.Result is not { } result)
        {
            return
            [
                new EscenarioVm(
                    "ahora",
                    "Ahora",
                    DateOnly.FromDateTime(DateTime.Today),
                    0m,
                    0m,
                    0m,
                    "Sin datos",
                    "neutral",
                    true,
                    false,
                    "No se pudo calcular la simulación.",
                    [],
                    new RecomendacionVm(
                        "SIN_DATOS",
                        "Advertir",
                        "AHORA",
                        "No se pudo calcular la recomendación",
                        "Puedes reintentar o revisar el último resultado.",
                        null,
                        "Reintentar",
                        null,
                        false,
                        []))
            ];
        }

        var now = result.Months.FirstOrDefault(month => month.Offset == 0);
        var baseMandatory = now?.MandatoryCents ?? 0;
        var baseChoice = now?.ChoiceCents ?? 0;
        var firstViable = result.Months
            .Where(month => month.Offset > 0 && month.Viable)
            .OrderBy(month => month.Offset)
            .FirstOrDefault();

        return result.Months.Select(month =>
        {
            var isCurrent = month.Offset == 0;
            var label = isCurrent ? "Ahora" : MonthLabel(month.MonthStart);
            var delay = month.MandatoryCents - baseMandatory;
            var choiceDelta = month.ChoiceCents - baseChoice;
            var rows = new List<ImpactoFilaVm>
            {
                new("Primer bloque", Days(baseMandatory), Days(month.MandatoryCents), Delta(delay), Tono(delay)),
                new("Elección", Days(baseChoice), Days(month.ChoiceCents), Delta(choiceDelta), Tono(choiceDelta)),
                new("Saldo proyectado", Days(result.Months.FirstOrDefault()?.UsableCents ?? 0), Days(month.UsableCents), null, "Neutral")
            };

            var state = month.Impossible ? "No viable" : month.Viable ? (delay > 0 ? "Advertencia" : "Viable") : "No viable";
            var tone = month.Impossible ? "danger" : delay > 0 ? "warning" : "success";
            var recommendation = BuildRecommendation(result, month, firstViable, isCurrent);
            return new EscenarioVm(
                $"mes-{month.Offset}",
                label,
                month.MonthStart,
                PlanningCents.ToDays(month.MandatoryCents),
                PlanningCents.ToDays(month.ChoiceCents),
                PlanningCents.ToDays(month.UsableCents),
                state,
                tone,
                isCurrent,
                month.Viable,
                month.Reason,
                rows,
                recommendation);
        }).ToList();
    }

    private static RecomendacionVm BuildRecommendation(
        PostponementResult result,
        PostponementMonthResult month,
        PostponementMonthResult? firstViable,
        bool isCurrent)
    {
        var title = isCurrent ? "Planifica ahora" : $"Posponer a {MonthLabel(month.MonthStart)}";
        var detail = isCurrent
            ? $"Primer bloque: {VacationUi.Days(PlanningCents.ToDays(month.MandatoryCents))} días. Elección disponible: {VacationUi.Days(PlanningCents.ToDays(month.ChoiceCents))} días."
            : $"En {MonthLabel(month.MonthStart)} el saldo proyectado será {VacationUi.Days(PlanningCents.ToDays(month.UsableCents))} y el primer bloque obligatorio será {VacationUi.Days(PlanningCents.ToDays(month.MandatoryCents))}; " +
              $"pierdes {VacationUi.Days(PlanningCents.ToDays(Math.Max(0, (result.Months.FirstOrDefault()?.ChoiceCents ?? 0) - month.ChoiceCents)))} días de elección.";

        if (month.Impossible)
        {
            return new RecomendacionVm(
                "POSTERGACION_INVIABLE",
                "Bloquear",
                isCurrent ? "AHORA" : "POSTERGAR",
                isCurrent ? "No hay distribución viable" : $"Postergar a {MonthLabel(month.MonthStart)} no es viable",
                "Postergar no es viable: el riesgo no alcanza a cubrirse.",
                null,
                null,
                firstViable is null ? null : $"La fecha más tardía viable es {MonthLabel(firstViable.MonthStart)}.",
                false,
                []);
        }

        if (isCurrent)
        {
            return new RecomendacionVm(
                "PLANIFICAR_AHORA",
                "Info",
                "AHORA",
                $"Planifica {VacationUi.Days(PlanningCents.ToDays(month.MandatoryCents))} días ahora",
                $"Primer bloque: {VacationUi.Days(PlanningCents.ToDays(month.MandatoryCents))} días. Elección disponible: {VacationUi.Days(PlanningCents.ToDays(month.ChoiceCents))} días.",
                null,
                "Aplicar sugerencia",
                null,
                false,
                []);
        }

        var requiresJustification = month.MandatoryCents > (result.Months.FirstOrDefault()?.MandatoryCents ?? 0);
        return new RecomendacionVm(
            requiresJustification ? "POSTERGACION_AUMENTA_BLOQUE" : "ESCENARIO_ALTERNATIVO",
            requiresJustification ? "Justificar" : "Info",
            "POSTERGAR",
            title,
            detail,
            requiresJustification ? $"Deltas: bloque {Delta(month.MandatoryCents - (result.Months.FirstOrDefault()?.MandatoryCents ?? 0))}, elección {Delta(month.ChoiceCents - (result.Months.FirstOrDefault()?.ChoiceCents ?? 0))}." : null,
            requiresJustification ? "Aplicar y justificar" : "Aplicar escenario",
            null,
            requiresJustification,
            []);
    }

    private static IReadOnlyList<AdvertenciaVm> BuildWarnings(
        VacationMatrizRowDto row,
        EscenarioVm? baseScenario,
        string? dataWarning)
    {
        var warnings = new List<AdvertenciaVm>();
        if (dataWarning is not null)
        {
            warnings.Add(new AdvertenciaVm("Advertir", "DATOS_INCOMPLETOS", dataWarning, false));
        }
        if (row.FaltanteMeta > 0m)
        {
            warnings.Add(new AdvertenciaVm(
                row.Priority is "critico" or "regularizacion" ? "Justificar" : "Advertir",
                "RIESGO_NO_CUBIERTO",
                $"El plan no cubre {VacationUi.Days(row.FaltanteMeta)} d en riesgo. Puedes agregar un bloque antes del {VacationUi.Date(row.NextExpiration)} o justificar la decisión.",
                row.Priority is "critico" or "regularizacion"));
        }
        if (row.EsAdelanto)
        {
            warnings.Add(new AdvertenciaVm(
                "Justificar",
                "ADELANTO_POLITICA",
                "Este bloque usa adelanto: estos días se generan después de esta fecha. Puedes ajustar la fecha o justificar el adelanto.",
                true));
        }
        return warnings;
    }

    private static decimal PlanAdelanto(VacationMatrizRowDto row, VacationPlanContextDto context) =>
        row.EsAdelanto
            ? VacationPlanFifo.Project(context, row.DaysPlanned)
                .Where(allocation => allocation.Kind == "truncas")
                .Sum(allocation => allocation.Days)
            : 0m;

    private static string ModeLabel(VacationMatrizRowDto row) =>
        row.Priority switch
        {
            "regularizacion" => "Salvación",
            "critico" => "Vencimiento",
            "alto" => "Preventivo",
            _ => "Preventivo"
        };

    private static string KindLabel(string kind) => kind switch
    {
        "buk" => "Pendiente en Buk",
        "confirmado" => "Confirmado",
        "gozado" => "Gozado",
        _ => "Planificado"
    };

    private static string ShortBag(string kind) => kind switch
    {
        "vencidas" => "Vencidas",
        "acumuladas" => "Acum.",
        "por_vencer" => "Por vencer",
        "alto" => "Alto",
        "disponibles" => "Legal",
        "truncas" => "Truncas",
        _ => kind
    };

    private static string MonthLabel(DateOnly date) =>
        new CultureInfo("es-PE").DateTimeFormat.GetMonthName(date.Month) is { Length: > 0 } name
            ? $"{char.ToUpper(name[0], CultureInfo.GetCultureInfo("es-PE"))}{name[1..]} {date.Year}"
            : date.ToString("MM/yyyy", CultureInfo.InvariantCulture);

    private static string Days(decimal cents) => $"{VacationUi.Days(PlanningCents.ToDays((int)cents))} d";

    private static string Delta(decimal cents) =>
        cents == 0m ? "—" : $"{(cents > 0m ? "+" : "−")}{VacationUi.Days(PlanningCents.ToDays((int)Math.Abs(cents)))} d";

    private static string Tono(decimal value) =>
        value > 0m ? "Costo" : value < 0m ? "Beneficio" : "Neutral";

    private static decimal ParseDays(string value) =>
        decimal.TryParse(value.Replace(" d", string.Empty), NumberStyles.Number, CultureInfo.InvariantCulture, out var result)
            ? result
            : 0m;
}





