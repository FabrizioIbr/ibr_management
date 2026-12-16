using System.Globalization;
using Ibr.Application.Time;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Application.Vacations.Planning.Contratos;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Infrastructure.Vacations;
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
    IReadOnlyList<PeriodoVacacionalVm> Periodos,
    IReadOnlyList<EscenarioVm> Scenarios,
    IReadOnlyList<AdvertenciaVm> Warnings,
    bool CanEdit,
    string Priority,
    bool RegularizacionLibre,
    string? DataWarning,
    ResultadoRitmo? Ritmo = null,
    decimal PlanningCoveredDays = 0m,
    decimal PendingPlanningDays = 0m,
    decimal LocalUnconciliatedDays = 0m,
    decimal ConciliatedBukDays = 0m,
    int PendingConciliations = 0,
    IReadOnlyList<FraccionamientoPeriodoVm>? FractionationPeriods = null,
    decimal ReservasAprobadas = 0m,
    decimal SaldoDisponible = 0m);

public sealed record FraccionamientoPeriodoVm(
    string Period,
    DateOnly? ExpirationDate,
    VacationFractionationPolicy Policy,
    VacationFractionationFunctionalState State,
    bool IsInAccrual,
    VacationFractionationBlockState Fixed7,
    VacationFractionationBlockState Fixed8,
    VacationFractionationBlockState Flexible,
    IReadOnlyList<VacationFractionationPlanned>? Planned = null,
    VacationExpiredPolicy ExpiredPolicy = VacationExpiredPolicy.Carry);

public sealed record PeriodoVacacionalVm(
    string Label,
    decimal Days,
    DateOnly? VenceEl,
    bool EsProporcional,
    DateOnly Start,
    DateOnly Limit,
    string Estado,
    bool IsCurrent,
    string Modo,
    decimal Faltante,
    decimal PlanCovered,
    decimal BukCovered,
    decimal AdelantoDays,
    FraccionamientoPeriodoVm? Fractionation = null,
    DateOnly? PeriodStart = null);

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
    string? Motivo,
    DateOnly? RiskDate = null,
    decimal Piso = 0m,
    bool EsLibre = false,
    bool IsMonthCovered = false,
    decimal CoveredDays = 0m,
    string? Zona = null,
    decimal HolguraMeses = 0m,
    DateOnly? FechaLimite = null,
    string? MensajeCodigo = null,
    string? MensajeTexto = null,
    decimal MinimoEsteMes = 0m,
    decimal MinimoMesSiguiente = 0m,
    bool Habilitado = true,
    decimal DiasPorCubrir = 0m,
    decimal Recomendado = 0m)
{
    public bool PermiteGuardarBajoPiso => IsMonthCovered
        || Zona is "Libre" or "UltimoMesLibre" or "Inviable" or "Reduccion" or "Cubierto";

    /// <summary>Objetivo total del mes: recomendado cuando existe, mínimo cuando es exigible.</summary>
    public decimal ObjetivoRecomendado => Recomendado > 0m ? Recomendado : MinimoEsteMes;

    /// <summary>Días que faltan para el objetivo total, descontando una sola vez la cobertura existente.</summary>
    public decimal DiasPendientesObjetivo => IsMonthCovered
        ? 0m
        : Math.Max(0m, ObjetivoRecomendado - CoveredDays);
}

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
    string? InvalidReason,
    int? MatchVacationId = null,
    string? BukStatus = null,
    DateTime? RequestedAt = null,
    DateTime? ApprovedAt = null,
    string? PlanStatus = null,
    string? PlanNotes = null,
    string? PlanCreatedBy = null,
    string? ConnectId = null,
    int? SolicitudId = null);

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
    RecomendacionVm Recommendation,
    decimal Piso = 0m);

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
    TimeProvider clock,
    ILogger<PlanningCenterPresenter>? logger = null,
    IConfiguration? configuration = null,
    VacationFractionationService? fractionationService = null)
{
    private bool DiagnosticoMpav => configuration?.GetValue<bool>("DiagnosticoMpav") == true;
    private bool MpavRecommendationsEnabled => configuration?.GetValue<bool>("PlanificacionControl:MpavRecommendationsEnabled") == true;
    private bool MpavEnforceMinimum => configuration?.GetValue<bool>("PlanificacionControl:MpavEnforceMinimum") == true;
    private DateOnly PlanningControlStart => DateOnly.TryParse(
        configuration?["PlanificacionControl:FechaInicioControlPlanificacion"], out var configuredStart)
        ? configuredStart
        : PlanificacionControlOptions.DefaultStart;

    public static string? MinimumGuardMessage(MesPlanVm? month, decimal requested, decimal piso)
    {
        if (month?.PermiteGuardarBajoPiso == true || piso <= 0m) return null;
        if (requested <= 0m || requested >= piso) return null;

        return $"Debes planificar al menos {VacationUi.Days(piso)} días en {month?.Label ?? "este mes"}. Te faltan {VacationUi.Days(Math.Max(0m, piso - requested))} días para cumplir el mínimo.";
    }

    public Task<ImpactoPlan?> SimularImpactoAsync(
        int bossEmployeeId,
        int employeeId,
        DateOnly start,
        DateOnly end,
        RitmoPeriodInput? period = null,
        DateOnly? start2 = null,
        DateOnly? end2 = null,
        int? excludePlanId = null,
        CancellationToken cancellationToken = default) =>
        facade.SimularRangoAsync(
            new RangoSimulacionRequest(
                bossEmployeeId,
                employeeId,
                Unrestricted: false,
                start,
                end,
                Period: period,
                Inicio2: start2,
                Fin2: end2,
                ExcludePlanId: excludePlanId),
            cancellationToken);

    public Task<ImpactoPlan?> SimularContextoAsync(
        int bossEmployeeId,
        int employeeId,
        RitmoPeriodInput? period = null,
        int? excludePlanId = null,
        CancellationToken cancellationToken = default) =>
        facade.SimularContextoAsync(
            new RangoSimulacionRequest(
                bossEmployeeId,
                employeeId,
                false,
                default,
                default,
                Period: period,
                ExcludePlanId: excludePlanId),
            cancellationToken);
    public async Task<CentroPlanificacionVm?> LoadAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default,
        int horizonMonths = 12)
    {
        var contextTimer = System.Diagnostics.Stopwatch.StartNew();
        var context = await team.GetPlanContextAsync(bossEmployeeId, employeeId, unrestricted, cancellationToken, horizonMonths);
        if (context is null) return null;
        logger?.LogInformation("[Planificación] plan_context_ms={ElapsedMs} employee={EmployeeId}", contextTimer.ElapsedMilliseconds, employeeId);

        var today = clock.PeruToday();
        var matrixHorizonMonths = Math.Clamp(horizonMonths, 12, 60);
        var matriz = context.PlanningMatrix;
        if (matriz is null)
            throw new InvalidOperationException("El contexto individual de planificación no incluyó su matriz mensual.");
        var row = matriz.Rows.FirstOrDefault(candidate => candidate.EmployeeId == employeeId);
        if (row is null) return null;
        var balanceBossName = row.BossName;

        RitmoResponse? ritmoResponse = null;
        string? dataWarning = null;
        IReadOnlyList<FraccionamientoPeriodoVm> fractionation = [];
        if (fractionationService is not null)
        {
            var fractionationTimer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                fractionation = (await fractionationService.BuildAsync([employeeId], today, includePersistedMetadata: true, cancellationToken: cancellationToken))
                    .Select(item => new FraccionamientoPeriodoVm(item.Period, item.ExpirationDate ?? item.PeriodEnd, item.Policy,
                        item.FunctionalState, item.IsInAccrual, item.Fixed7, item.Fixed8, item.Flexible, item.Planned, item.ExpiredPolicy))
                    .ToArray();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger?.LogWarning(exception, "No se pudo leer el progreso de fraccionamiento para {EmployeeId}", employeeId);
                dataWarning = "No se pudo leer el progreso de los descansos vacacionales.";
            }
            logger?.LogInformation("[Planificación] fraccionamiento por periodo: {ElapsedMs} ms para empleado {EmployeeId}", fractionationTimer.ElapsedMilliseconds, employeeId);
        }

        var periodContextTimer = System.Diagnostics.Stopwatch.StartNew();
        var periodos = BuildPeriodiosWithFractionation(BuildPeriodos(row, today), fractionation);
        var activePeriod = periodos
            .Where(periodo => periodo.Limit >= today)
            .OrderBy(periodo => periodo.Limit)
            .FirstOrDefault()
            ?? periodos.OrderBy(periodo => periodo.Limit).FirstOrDefault();
        var periodContextElapsedMs = periodContextTimer.ElapsedMilliseconds;

        var rhythmTimer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (MpavRecommendationsEnabled || MpavEnforceMinimum)
            {
                RitmoPeriodInput? periodInput = activePeriod is null
                    ? null
                    : new RitmoPeriodInput(
                        activePeriod.Label,
                        activePeriod.Start,
                        activePeriod.Limit,
                        activePeriod.Days,
                        activePeriod.Faltante,
                        activePeriod.EsProporcional);
                ritmoResponse = await facade.GetRitmoAsync(
                    new RitmoRequest(bossEmployeeId, employeeId, unrestricted, matrixHorizonMonths, today, periodInput), cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            dataWarning ??= "No se pudo calcular el ritmo. Se muestra el escenario actual.";
        }
        if (MpavRecommendationsEnabled || MpavEnforceMinimum)
            logger?.LogInformation("[Planificación] rhythm_load_ms={ElapsedMs} employee={EmployeeId}", rhythmTimer.ElapsedMilliseconds, employeeId);

        var ritmo = ritmoResponse?.Resultado ?? ((MpavRecommendationsEnabled || MpavEnforceMinimum) ? MotorRitmoForma.Calcular(new EntradaRitmo(
            today,
            row.LimitExpiration ?? row.NextExpiration ?? today.AddMonths(6),
            row.DiasEnRiesgo,
            row.SaldoDevengado,
            Nivel: "operativo",
            TasaDevengoMensual: new AccrualPolicy().DaysPerMonth)) : null);

        if (DiagnosticoMpav && ritmo is not null)
        {
            logger?.LogInformation(
                "[DIAG-MPAV] Presenter ritmo: modo={Modo} s={S} m={M} piso={Piso} eleccion={Eleccion}",
                ritmo.Modo,
                ritmo.S,
                ritmo.M,
                ritmo.PisoActual,
                ritmo.EleccionActual);
        }
        var scenarios = MpavRecommendationsEnabled
            ? BuildScenarios(ritmoResponse, today)
            : Array.Empty<EscenarioVm>();
        var baseScenario = scenarios.FirstOrDefault(scenario => scenario.IsCurrent) ?? scenarios.FirstOrDefault();
        var months = BuildMonths(matriz, row, scenarios, ritmo, today, ritmoResponse?.ConExistentes,
            showRecommendations: MpavRecommendationsEnabled, enforceMinimum: MpavEnforceMinimum,
            currentMonthEnabled: today >= PlanningControlStart);
        if (DiagnosticoMpav)
        {
            foreach (var month in months)
            {
                logger?.LogInformation(
                    "[DIAG-MPAV][UI] empleado={EmployeeId} mes={Mes} zona={Zona} piso={Piso} min={Minimo} siguiente={Siguiente} recomendado={Recomendado} cubierto={Cubierto} permiteBajoPiso={Permite}",
                    employeeId,
                    month.Label,
                    month.Zona,
                    month.Piso,
                    month.MinimoEsteMes,
                    month.MinimoMesSiguiente,
                    month.Recomendado,
                    month.IsMonthCovered,
                    month.PermiteGuardarBajoPiso);
            }
        }
        var historyTimer = System.Diagnostics.Stopwatch.StartNew();
        var blocks = BuildBlocks(row, context);
        var bags = BuildBags(row, context);
        logger?.LogInformation("[Planificación] period_context_ms={PeriodContextMs} history_blocks_bags_ms={HistoryMs} employee={EmployeeId}", periodContextElapsedMs, historyTimer.ElapsedMilliseconds, employeeId);

        // Perspectiva de planificación: local + conciliado. BUK no conciliado no entra aquí.
        var enRiesgo = row.DiasEnRiesgo;
        var planLocal = row.LocalUnconciliatedDays;
        var solicitado = row.ConciliatedBukDays;
        var planningCovered = row.PlanningCoveredDays;
        var porPlanificar = row.PendingPlanningDays;

        return new CentroPlanificacionVm(
            row.EmployeeId,
            row.FullName,
            balanceBossName ?? "Jefe directo",
            row.NextExpiration is { } next ? $"Vence {VacationUi.Date(next)}" : "Sin vencimiento pendiente",
            "CARRY",
            ModeLabel(row),
            row.SaldoTotalBuk,
            porPlanificar,
            enRiesgo,
            planLocal,
            solicitado,
            row.NextExpiration,
            planningCovered,
            Math.Max(0m, row.SaldoTotalBuk - planningCovered),
            PlanAdelanto(row, context),
            PlanAdelanto(row, context) > 0m,
            months,
            blocks,
            bags,
            periodos,
            scenarios,
            BuildWarnings(row, baseScenario, dataWarning),
            true,
            row.Priority,
            row.DaysVencido + row.DiasAcumulados > 0m,
            dataWarning,
            ritmo,
            row.PlanningCoveredDays,
            row.PendingPlanningDays,
            row.LocalUnconciliatedDays,
            row.ConciliatedBukDays,
            row.PendingConciliations,
            fractionation,
            row.ReservasAprobadas,
            row.SaldoDisponible);
    }

    private static IReadOnlyList<PeriodoVacacionalVm> BuildPeriodos(VacationMatrizRowDto row, DateOnly today)
    {
        if (row.PeriodsCoverage.Count == 0) return [];

        return row.PeriodsCoverage
            .OrderBy(periodo => periodo.Limit)
            .ThenBy(periodo => periodo.Label, StringComparer.OrdinalIgnoreCase)
            .Select(periodo => new PeriodoVacacionalVm(
                periodo.Label,
                periodo.SaldoPeriodo,
                periodo.Limit,
                periodo.EsTrunco,
                periodo.Start > today ? periodo.Start : today,
                periodo.Limit,
                periodo.EsTrunco ? "En formación" : "Con saldo",
                periodo.IsCurrent,
                periodo.EsTrunco ? "EnFormacion" : "Vigente",
                periodo.Faltante,
                periodo.PlanCovered,
                periodo.BukCovered,
                periodo.EsTrunco ? Math.Max(0m, row.DiasTruncas) : 0m,
                PeriodStart: periodo.PeriodStart ?? periodo.Start))
            .ToList();
    }

    private static IReadOnlyList<PeriodoVacacionalVm> BuildPeriodiosWithFractionation(
        IReadOnlyList<PeriodoVacacionalVm> periods,
        IReadOnlyList<FraccionamientoPeriodoVm> fractionation) => periods
        .Select(period =>
        {
            var matches = fractionation.Where(item => item.ExpirationDate == period.Limit).ToArray();
            if (matches.Length != 1) return period;
            return period with
            {
                Fractionation = matches[0],
                Modo = matches[0].IsInAccrual ? "EnFormacion" : "Vigente"
            };
        })
        .ToArray();

    private static IReadOnlyList<MesPlanVm> BuildMonths(
        VacationMatrizDto matriz,
        VacationMatrizRowDto row,
        IReadOnlyList<EscenarioVm> scenarios,
        ResultadoRitmo? ritmo,
        DateOnly today,
        ImpactoPlan? conExistentes = null,
        bool showRecommendations = true,
        bool enforceMinimum = true,
        bool currentMonthEnabled = true)
    {
        var currentMonth = new DateOnly(today.Year, today.Month, 1);
        var lastCurveMonth = ritmo?.CurvaPiso.LastOrDefault()?.Mes;
        var trackedMonths = matriz.Months
            .Select(month => new DateOnly(month.Year, month.Month, 1))
            .Where(month => month >= currentMonth
                            && (lastCurveMonth is null || month <= lastCurveMonth))
            .Distinct()
            .OrderBy(month => month)
            .ToList();

        var coveredByMonth = trackedMonths.ToDictionary(
            month => month,
            month =>
            {
                var point = ritmo?.CurvaPiso.FirstOrDefault(item => item.Mes == month);
                var conMonth = conExistentes?.Meses.FirstOrDefault(item => item.Mes == month);
                var risk = row.MonthlyRisks.FirstOrDefault(candidate =>
                    candidate.Year == month.Year && candidate.Month == month.Month);
                var plannedDays = Math.Max(risk?.CoveredDays ?? 0m, conMonth?.DiasExistentes ?? 0m);
                var target = Math.Max(point?.Piso ?? 0m, conMonth?.Piso ?? 0m);
                return (IsCovered: plannedDays > 0m && target > 0m && plannedDays >= target, PlannedDays: plannedDays);
            });

        var months = new List<MesPlanVm>();
        foreach (var month in matriz.Months)
        {
            var monthStart = new DateOnly(month.Year, month.Month, 1);
            if (monthStart < currentMonth) continue;
            if (lastCurveMonth is { } lastMonth && monthStart > lastMonth) continue;

            var risk = row.MonthlyRisks.FirstOrDefault(candidate =>
                candidate.Year == month.Year && candidate.Month == month.Month);
            var scenario = scenarios.FirstOrDefault(candidate => candidate.Label.StartsWith(month.Label, StringComparison.OrdinalIgnoreCase));
            var punto = ritmo?.CurvaPiso.FirstOrDefault(candidate =>
                candidate.Mes.Year == month.Year && candidate.Mes.Month == month.Month);
            var conMonth = conExistentes?.Meses.FirstOrDefault(candidate =>
                candidate.Mes.Year == month.Year && candidate.Mes.Month == month.Month);
            var riskDetail = risk?.RiskDetails.FirstOrDefault(detail => detail.RemainingDays > 0m)
                ?? risk?.RiskDetails.FirstOrDefault();

            var coveredInfo = coveredByMonth.TryGetValue(monthStart, out var coveredMonth)
                ? coveredMonth
                : (IsCovered: false, PlannedDays: 0m);
            var isCovered = conMonth?.Zona == MotorRitmoForma.ModoCubierto;
            var zona = !showRecommendations && !enforceMinimum ? null : isCovered
                ? MotorRitmoForma.ModoCubierto
                : conMonth?.Zona ?? punto?.Zona;

            var minimoEsteMes = conMonth?.MinimoEsteMes ?? punto?.MinimoEsteMes ?? punto?.Piso ?? 0m;
            var minimoSiguiente = conMonth?.MinimoMesSiguiente ?? punto?.MinimoMesSiguiente ?? 0m;
            var obligation = isCovered ? 0m : conMonth?.Obligatorio ?? punto?.Obligatorio ?? 0m;
            var eleccion = isCovered ? 0m : conMonth?.Eleccion ?? punto?.Eleccion ?? 0m;
            var coveredDays = Math.Max(coveredInfo.PlannedDays, conMonth?.DiasExistentes ?? 0);

            months.Add(new MesPlanVm(
                month.Year,
                month.Month,
                month.Label,
                risk?.RemainingDays ?? 0m,
                scenario?.ProjectedBalance ?? 0m,
                obligation,
                eleccion,
                !isCovered && zona == MotorRitmoForma.ModoLibre,
                false,
                punto?.Viable ?? scenario?.Viable ?? true,
                month.Year == today.Year && month.Month == today.Month,
                punto?.Motivo ?? scenario?.Motivo,
                riskDetail?.ExpirationDate,
                minimoEsteMes,
                !isCovered && zona == MotorRitmoForma.ModoLibre,
                isCovered,
                coveredDays,
                zona,
                punto?.HolguraMeses ?? 0m,
                ritmo?.FechaLimite,
                zona,
                null,
                minimoEsteMes,
                minimoSiguiente,
                monthStart > currentMonth || (monthStart == currentMonth && currentMonthEnabled)
                    || punto is not null || conMonth is not null,
                ritmo?.S ?? 0m,
                showRecommendations ? punto?.Recomendado ?? 0m : 0m));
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
                    null,
                    block.MatchVacationId,
                    block.BukStatus,
                    block.RequestedAt,
                    block.ApprovedAt,
                    block.PlanStatus,
                    block.PlanNotes,
                    block.PlanCreatedBy,
                    block.ConnectId,
                    block.SolicitudId);
            })
            .ToList();

    private static IReadOnlyList<BolsaPlanVm> BuildBags(VacationMatrizRowDto row, VacationPlanContextDto context)
    {
        var allocations = VacationPlanFifo.Project(context, row.DaysPlanned)
            .GroupBy(allocation => allocation.Kind)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Days));

        var rows = new List<BolsaPlanVm>();

        Add("vencidas", "Prioridad de saldos vencidos", 1, b => b.Kind == "vencidas", "El tratamiento depende de la política vigente de vencimientos.");
        Add("acumuladas", "Acumuladas", 2, b => b.Kind == "acumuladas", "Se consumen después de las vencidas.");
        Add("legales", "Legales", 3, b => b.Kind is "por_vencer" or "alto" or "disponibles", "Son el saldo legal normal.");
        Add("truncas", "En formación", 4, b => b.Kind == "truncas", "Estos derechos aún no están consolidados.");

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

    private static IReadOnlyList<EscenarioVm> BuildScenarios(RitmoResponse? response, DateOnly today)
    {
        if (response?.Resultado is not { } ritmo || ritmo.CurvaPiso.Count == 0)
        {
            return
            [
                new EscenarioVm(
                    "ahora",
                    "Ahora",
                    today,
                    0m,
                    0m,
                    0m,
                    "Sin datos",
                    "neutral",
                    true,
                    false,
                    "No se pudo calcular la simulaci\u00f3n.",
                    [],
                    new RecomendacionVm(
                        "SIN_DATOS",
                        "Advertir",
                        "AHORA",
                        "No se pudo calcular la recomendaci\u00f3n",
                        "Puedes reintentar o revisar el \u00faltimo resultado.",
                        null,
                        "Reintentar",
                        null,
                        false,
                        []))
            ];
        }

        var basePoint = ritmo.CurvaPiso[0];
        var sNeto = PlanningCents.ToDays(response.SNetoCents ?? 0);
        var ahoraPiso = ritmo.M > 0 ? Math.Ceiling(sNeto / ritmo.M) : 0m;
        var scenarios = new List<EscenarioVm>
        {
            new(
                "ahora",
                "Ahora",
                today,
                ahoraPiso,
                ahoraPiso,
                0m,
                "Viable",
                "success",
                true,
                true,
                null,
                [
                    new("S neto", Days(sNeto), Days(sNeto), null, "Neutral"),
                    new("Piso ahora", Days(ahoraPiso), Days(ahoraPiso), null, "Neutral")
                ],
                new RecomendacionVm(
                    "PLANIFICAR_AHORA",
                    "Info",
                    "AHORA",
                    $"Planifica {VacationUi.Days(sNeto)} d\u00edas ahora",
                    $"S neto tras planes existentes: {VacationUi.Days(sNeto)} d\u00edas.",
                    null,
                    "Aplicar sugerencia",
                    null,
                    false,
                    []),
                ahoraPiso)
        };

        foreach (var point in ritmo.CurvaPiso)
        {
            var isCurrent = point == basePoint;
            var label = isCurrent ? "Ahora" : MonthLabel(point.Mes);
            var conPlan = response.ConExistentes?.Meses.FirstOrDefault(month => month.Mes == point.Mes);
            var deltaPiso = point.Piso - basePoint.Piso;
            var deltaObligatorio = point.Obligatorio - basePoint.Obligatorio;
            var deltaEleccion = point.Eleccion - basePoint.Eleccion;
            var rows = new List<ImpactoFilaVm>
            {
                new("Piso postergaci\u00f3n", Days(basePoint.Piso), Days(point.Piso), Delta(deltaPiso), Tono(deltaPiso)),
                new("Obligatorio", Days(basePoint.Obligatorio), Days(point.Obligatorio), Delta(deltaObligatorio), Tono(deltaObligatorio)),
                new("Elecci\u00f3n", Days(basePoint.Eleccion), Days(point.Eleccion), Delta(deltaEleccion), Tono(deltaEleccion)),
                new("Piso con planes", Days(basePoint.Piso), Days(conPlan?.Piso ?? point.Piso), null, "Neutral"),
                new("Aporte planes", "0 d", Days(conPlan?.DiasExistentes ?? 0), null, "Neutral")
            };

            var state = !point.Viable
                ? "No viable"
                : point.Zona == MotorRitmoForma.ModoReduccion
                    ? "Advertencia"
                    : deltaPiso > 0 ? "Advertencia" : "Viable";
            var tone = !point.Viable ? "danger" : point.Zona == MotorRitmoForma.ModoReduccion || deltaPiso > 0 ? "warning" : "success";
            var recommendation = BuildRecommendation(ritmo, point, basePoint, isCurrent);
            scenarios.Add(new EscenarioVm(
                $"mes-{point.Mes:yyyyMM}",
                label,
                point.Mes,
                point.Obligatorio,
                point.Eleccion,
                0m,
                state,
                tone,
                isCurrent,
                point.Viable,
                point.Motivo,
                rows,
                recommendation,
                point.Piso));
        }

        return scenarios;
    }
    private static RecomendacionVm BuildRecommendation(
        ResultadoRitmo ritmo,
        CurvaPisoItem point,
        CurvaPisoItem basePoint,
        bool isCurrent)
    {
        var label = isCurrent ? "ahora" : MonthLabel(point.Mes);
        if (ritmo.Modo == MotorRitmoForma.ModoCubierto)
        {
            return new RecomendacionVm(
                "PERIODO_CUBIERTO",
                "Ok",
                "CUBIERTO",
                "Periodo cubierto",
                "Todos los d\u00edas ya est\u00e1n planificados o en tr\u00e1mite en Buk.",
                null,
                null,
                null,
                false,
                []);
        }

        if (!point.Viable)
        {
            return new RecomendacionVm(
                "MES_INVIABLE",
                "Bloquear",
                isCurrent ? "AHORA" : "POSTERGAR",
                $"No viable en {label}",
                $"El piso de {VacationUi.Days(point.Piso)} d\u00edas supera los d\u00edas disponibles del mes.",
                null,
                null,
                "Puedes elegir otro mes.",
                false,
                []);
        }

        if (point.Zona == MotorRitmoForma.ModoReduccion)
        {
            return new RecomendacionVm(
                "REDUCCION",
                "Justificar",
                "REDUCCI\u00d3N",
                $"Planifica {VacationUi.Days(point.Recomendado)} d\u00edas en {label}",
                $"Cada d\u00eda que tomes reduce la p\u00e9rdida estimada. Piso: {VacationUi.Days(point.Piso)} d\u00edas.",
                null,
                "Aplicar y justificar",
                null,
                true,
                []);
        }

        if (isCurrent)
        {
            return new RecomendacionVm(
                "PLANIFICAR_AHORA",
                "Info",
                "AHORA",
                $"Planifica {VacationUi.Days(point.Piso)} d\u00edas ahora",
                $"Piso: {VacationUi.Days(point.Piso)} d\u00edas. Elecci\u00f3n disponible: {VacationUi.Days(point.Eleccion)} d\u00edas.",
                null,
                "Aplicar sugerencia",
                null,
                false,
                []);
        }

        var requiresJustification = point.Piso > basePoint.Piso;
        return new RecomendacionVm(
            requiresJustification ? "POSTERGACION_AUMENTA_BLOQUE" : "ESCENARIO_ALTERNATIVO",
            requiresJustification ? "Justificar" : "Info",
            "POSTERGAR",
            $"Posponer a {label}",
            $"Piso: {VacationUi.Days(point.Piso)} d\u00edas. Elecci\u00f3n: {VacationUi.Days(point.Eleccion)} d\u00edas.",
            requiresJustification ? $"Deltas: piso {Delta(point.Piso - basePoint.Piso)}, elecci\u00f3n {Delta(point.Eleccion - basePoint.Eleccion)}." : null,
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
        "confirmado" => "Aprobado",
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
        "truncas" => "En formación",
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







