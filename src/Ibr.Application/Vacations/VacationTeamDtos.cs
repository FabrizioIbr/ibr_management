using Ibr.Application.Vacations.Planning;

namespace Ibr.Application.Vacations;

public sealed record VacationBalanceDto(
    int EmployeeId,
    string FullName,
    string Email,
    int? BossEmployeeId,
    string? BossName,
    decimal DaysGenerated,
    /// <summary>Saldo planificable: exclusivamente los días legales de la Caja A (los vencidos se reportan aparte en <see cref="DaysVencido"/>).</summary>
    decimal DaysPending,
    decimal DaysVencido,
    decimal DaysCritico,
    decimal DaysAlerta,
    decimal DaysSoonToExpire,
    DateOnly? NextExpiration,
    string RiskLevel,
    /// <summary>Días en solicitudes pre-aprobadas pendientes de gozar.</summary>
    decimal DaysPreApproved = 0,
    /// <summary>Días en solicitudes ya aprobadas (en curso/gozadas).</summary>
    decimal DaysApproved = 0,
    /// <summary>True si alguna solicitud fue borrada en Buk (RequiereAuditoria = 1).</summary>
    bool RequiresAudit = false,
    /// <summary>Vencimiento más próximo de los días por vencer o críticos; null si no hay ninguno.</summary>
    DateOnly? UpcomingExpiration = null,
    /// <summary>
    /// Prioridad del colaborador para planificar, con el peor caso:
    /// <c>regularizacion</c> (vencidos reales sin convenio), <c>critico</c> (días acumulados o
    /// vencen en menos de 3 meses), <c>alto</c> (vencen entre 3 y 6 meses) o <c>normal</c>.
    /// </summary>
    string Priority = "normal",
    /// <summary>Días que faltan para <see cref="NextExpiration"/>; null si no hay ningún vencimiento futuro.</summary>
    int? DaysToNextExpiration = null,
    /// <summary>
    /// Días con vencimiento futuro aunque caigan fuera de la ventana de alerta. Sirve para mostrar
    /// el saldo que en unos meses estará por vencer, no solo la cuenta regresiva del vencimiento.
    /// </summary>
    decimal DaysFutureExpiration = 0,
    /// <summary>Saldo disponible de la bolsa prioritaria (vencidas/acumuladas).</summary>
    decimal DiasPrioritarios = 0,
    /// <summary>Saldo disponible de la bolsa normal.</summary>
    decimal DiasNormales = 0,
    /// <summary>Saldo disponible de la bolsa trunca.</summary>
    decimal DiasTruncas = 0,
    /// <summary>Días prioritarios históricos que Buk ya descontó (referencia de reconciliación).</summary>
    decimal DiasHistoricosPrioritarios = 0,
    /// <summary>Vencimiento más próximo de la bolsa prioritaria, si queda saldo.</summary>
    DateOnly? PrioridadVencimiento = null,
    /// <summary>Días acumulados por convenio: última oportunidad antes de perderlos.</summary>
    decimal DiasAcumulados = 0)
{
    public bool HasActiveRequests => DaysPreApproved > 0 || DaysApproved > 0;

    /// <summary>Días que vencen dentro de la ventana de alerta (críticos + por vencer).</summary>
    public decimal DiasPorVencer => DaysSoonToExpire;

    /// <summary>
    /// Días en riesgo que hay que consumir primero: vencidos + acumulados + por vencer.
    /// El motor FIFO los gasta antes de que la bolsa normal pierda vigencia.
    /// </summary>
    public decimal DiasEnRiesgo => DaysVencido + DiasAcumulados + DiasPorVencer;

    /// <summary>
    /// Días que se muestran en «Próx. a vencer»: exclusivamente bolsas vigentes dentro del
    /// horizonte de vencimiento. Los vencidos/acumulados se muestran aparte y nunca se suman aquí.
    /// </summary>
    public decimal UpcomingExpirationDays => DiasPorVencer;

    /// <summary>Riesgo de planificación: Normal, Por Vencer o Crítico. Los vencidos son informativos.</summary>
    public string PlanningRiskLevel => DaysCritico > 0 ? "critico" : DaysAlerta > 0 ? "alerta" : "normal";

    /// <summary>Hay días en la bolsa prioritaria: deben consumirse antes de la normal y la trunca.</summary>
    public bool TieneBolsaPrioritaria => DiasPrioritarios > 0;

    /// <summary>Total del ledger maestro (prioritaria + normal + trunca).</summary>
    public decimal TotalLedger => DiasPrioritarios + DiasNormales + DiasTruncas;

    /// <summary>Orden jerárquico de severidad: Regularización, Crítico, Alto, Normal.</summary>
    public int PriorityRank => Priority switch
    {
        "regularizacion" => 0,
        "critico" => 1,
        "alto" => 2,
        _ => 3
    };
}

public sealed record VacationDashboardDto(
    int TeamSize,
    decimal TotalPendingDays,
    decimal TotalSoonToExpireDays,
    int MembersAtRisk,
    IReadOnlyDictionary<string, int> RiskCounts,
    IReadOnlyList<VacationBalanceDto> TopCritical,
    /// <summary>Colaboradores por prioridad: critico, alto, regularizacion y normal.</summary>
    IReadOnlyDictionary<string, int> PriorityCounts,
    /// <summary>Días por nivel de riesgo: vencido, por_vencer y normal.</summary>
    IReadOnlyDictionary<string, decimal> DaysRiskCounts,
    /// <summary>Filas mínimas para las leyendas interactivas (hover) del dashboard.</summary>
    IReadOnlyList<VacationDashboardMemberDto> Members,
    /// <summary>Ventana de días por vencer en lenguaje natural (ej. "Próximos 3 meses"), según la configuración.</summary>
    string SoonToExpireWindowText = "",
    /// <summary>Desglose por prioridad de los colaboradores en riesgo (ej. "(3 en Crítico y 2 en Alto)"); vacío si no hay.</summary>
    string AtRiskBreakdown = "");

/// <summary>Etiqueta en español de la prioridad del colaborador (compartida entre backend y UI).</summary>
public static class VacationPriorityLabel
{
    public static string Of(string? priority) => priority switch
    {
        "regularizacion" => "Regularización",
        "critico" => "Crítico",
        "alto" => "Alto",
        _ => "Normal"
    };
}

/// <summary>Datos mínimos de un colaborador para explicar cada segmento del dashboard.</summary>
public sealed record VacationDashboardMemberDto(
    int EmployeeId,
    string FullName,
    string Priority,
    decimal DaysPending,
    decimal DaysVencido,
    /// <summary>Días críticos + por vencer en la ventana configurada.</summary>
    decimal DaysPorVencer,
    DateOnly? NextExpiration,
    decimal DiasPrioritarios = 0,
    decimal DiasHistoricosPrioritarios = 0,
    DateOnly? PrioridadVencimiento = null,
    /// <summary>Días acumulados por convenio: se muestran junto con los vencidos.</summary>
    decimal DiasAcumulados = 0);

public sealed record VacationSettingsDto(int AlertDays, int CriticalDays);

/// <summary>Filtros del dashboard: área, cargo y grupo (un responsable y sus subordinados).</summary>
public sealed record VacationDashboardFilterDto(
    int? AreaId = null,
    int? CargoId = null,
    int? GroupEmployeeId = null);

public sealed record VacationFilterOptionDto(int Id, string Name);

public sealed record VacationDashboardFiltersDto(
    IReadOnlyList<VacationFilterOptionDto> Areas,
    IReadOnlyList<VacationFilterOptionDto> Cargos,
    IReadOnlyList<VacationFilterOptionDto> Groups);

/// <summary>Resultado de registrar o eliminar un plan de vacaciones (tabla Planificacion_Vacaciones) desde el portal.</summary>
public sealed record VacationPlanResult(
    bool Succeeded,
    int? PlanId = null,
    string? Error = null,
    Ibr.Application.Vacations.Planning.Contratos.ImpactoPlan? Impacto = null,
    IReadOnlyList<Ibr.Application.Vacations.Planning.Contratos.AdvertenciaRitmo>? Advertencias = null,
    int? SBrutoCents = null,
    IReadOnlyList<Ibr.Application.Vacations.Planning.ExistenteRitmo>? Existentes = null,
    /// <summary>
    /// Planes confirmados por el commit. Permite a la UI pintar de inmediato los descansos guardados
    /// (con sus ids reales) antes de reconstruir la información derivada.
    /// </summary>
    IReadOnlyList<VacationPlanPersistedDto>? Plans = null);

/// <summary>Plan realmente persistido, con su distribución de fraccionamiento confirmada.</summary>
public sealed record VacationPlanPersistedDto(
    int PlanId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days,
    string Estado,
    IReadOnlyList<VacationPlanPersistedLegDto>? Distribution = null)
{
    public bool IsSplit => Distribution is { Count: > 1 };
}

/// <summary>Tramo de distribución confirmado para un plan persistido.</summary>
public sealed record VacationPlanPersistedLegDto(
    string VinculoLaboralId,
    string EarningPeriodId,
    Ibr.Application.Vacations.Fractionation.VacationFractionationBlock Block,
    decimal Days,
    DateOnly StartDate,
    DateOnly EndDate);

/// <summary>
/// Desglose FIFO del consumo de un plan nuevo sobre el Historial (C4): en qué bolsas caerían los días
/// propuestos al registrar el plan, siguiendo el orden de consumo Vencidas â†’ Acumuladas â†’ Por Vencer
/// (&lt; 3 meses) â†’ Disponibles/Truncas. <see cref="DiasSinSaldo"/> es lo que excede el saldo total.
/// </summary>
public sealed record VacationPlanFifoBreakdownDto(
    decimal DiasVencidas,
    decimal DiasAcumuladas,
    decimal DiasPorVencer,
    decimal DiasDisponibles,
    decimal DiasSinSaldo,
    /// <summary>Días del periodo en curso (truncas) que se tomarían como adelanto.</summary>
    decimal DiasAdelanto = 0m)
{
    /// <summary>Días que caen dentro del saldo disponible (todas las bolsas menos el excedente).</summary>
    public decimal DiasCubiertos => DiasVencidas + DiasAcumuladas + DiasPorVencer + DiasDisponibles + DiasAdelanto;
}

/// <summary>Bolsa del saldo que el modal de planificación usa para proyectar el consumo FIFO.</summary>
/// <param name="Kind">Identificador estable: <c>vencidas</c>, <c>acumuladas</c>, <c>por_vencer</c>, <c>alto</c> o <c>disponibles</c>.</param>
/// <param name="Label">Texto visible en español.</param>
/// <param name="AvailableDays">Días disponibles en la bolsa.</param>
/// <param name="Expiration">Vencimiento más próximo de la bolsa (null si no aplica).</param>
public sealed record VacationPlanBucketDto(
    string Kind,
    string Label,
    decimal AvailableDays,
    DateOnly? Expiration);

/// <summary>Días que el plan propuesto tomaría de una bolsa concreta, en orden FIFO.</summary>
public sealed record VacationPlanAllocationDto(
    string Kind,
    string Label,
    decimal Days,
    DateOnly? Expiration,
    decimal AvailableDays,
    bool IsRisk)
{
    /// <summary>Días de la bolsa que no alcanzan a cubrir el plan (queda saldo).</summary>
    public decimal RemainingDays => Math.Max(0m, AvailableDays - Days);
}

/// <summary>
/// Contexto del colaborador para el modal de planificación: bolsas del saldo (con su vencimiento),
/// días ya planificados y días en riesgo, calculados con la misma regla que la Matriz de Riesgo.
/// </summary>
public sealed record VacationPlanContextDto(
    IReadOnlyList<VacationPlanBucketDto> Buckets,
    decimal DaysPlanned,
    decimal DaysInRisk,
    decimal PendingToPlan,
    DateOnly? CriticalDate,
    decimal TotalBalance,
    VacationMatrizDto? PlanningMatrix = null)
{
    /// <summary>Días en riesgo que siguen sin cubrir (nunca negativo).</summary>
    public decimal RemainingRisk => Math.Max(0m, DaysInRisk - DaysPlanned);
}

/// <summary>
/// Proyección FIFO local del plan sobre las bolsas del contexto. El orden es
/// Vencidas â†’ Acumuladas â†’ Por Vencer (&lt; 3 meses) â†’ Por Vencer (4-6 meses) â†’ Disponibles/Truncas.
/// No toca la base: solo reparte los días solicitados sobre las bolsas ya cargadas.
/// </summary>
public static class VacationPlanFifo
{
    public static IReadOnlyList<VacationPlanAllocationDto> Project(
        VacationPlanContextDto context,
        decimal requestedDays)
    {
        var remaining = Math.Max(0m, requestedDays);
        var allocations = new List<VacationPlanAllocationDto>(context.Buckets.Count + 1);

        foreach (var bucket in context.Buckets)
        {
            var take = Math.Min(Math.Max(0m, bucket.AvailableDays), remaining);
            remaining -= take;
            allocations.Add(new VacationPlanAllocationDto(
                bucket.Kind,
                bucket.Label,
                take,
                bucket.Expiration,
                Math.Max(0m, bucket.AvailableDays),
                IsRisk: bucket.Kind is "vencidas" or "acumuladas"));
        }

        if (remaining > 0m)
        {
            allocations.Add(new VacationPlanAllocationDto(
                "sin_saldo",
                "Sin saldo disponible",
                remaining,
                null,
                0m,
                IsRisk: true));
        }

        return allocations;
    }
}

/// <summary>Estados de un plan del jefe frente a Buk.</summary>
public static class VacationPlanStatus
{
    /// <summary>Plan registrado por el jefe; aún no existe en Buk una solicitud con esas fechas.</summary>
    public const string Pendiente = "Pendiente";

    /// <summary>Existe en Buk una solicitud del mismo colaborador con las mismas fechas.</summary>
    public const string Confirmado = "Confirmado";
}

/// <summary>Mes visible en la matriz de planificación.</summary>
public sealed record VacationMatrizMonthDto(int Year, int Month, string Label);

/// <summary>
/// Bloque de días en la matriz. Estados visuales:
/// "plan" (azul punteado: el jefe lo creó y aún no existe en Buk),
/// "ejecutado" (azul sólido: existe en Buk pero sin aprobar — submitted/pre_approved —, no resta saldo en C4),
/// "consolidado" (verde: solicitud approved en Buk y la conciliación es automática) y
/// "gozado" (celeste: consolidado con EndDate â‰¤ hoy, el colaborador ya descansó esos días).
/// </summary>
public sealed record VacationMatrizBlockDto(
    string Kind,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal CalendarDays,
    decimal WorkingDays,
    /// <summary>Solicitud de Buk (null si el bloque es solo un plan).</summary>
    int? VacationId = null,
    /// <summary>Estado interno de Buk: submitted, pre_approved, approved…</summary>
    string? BukStatus = null,
    DateTime? RequestedAt = null,
    DateTime? ApprovedAt = null,
    bool RequiresAudit = false,
    /// <summary>Plan del jefe en Planificacion_Vacaciones (null si el bloque solo viene de Buk).</summary>
    int? PlanId = null,
    string? PlanStatus = null,
    string? PlanNotes = null,
    string? PlanCreatedBy = null,
    /// <summary>Conciliación plan â†” solicitud. La matriz actual solo usa <c>exacto</c>; el campo se conserva por compatibilidad.</summary>
    string? MatchStatus = null,
    /// <summary>Solicitud de Buk con la que se comparó el plan.</summary>
    int? MatchVacationId = null,
    DateOnly? MatchStartDate = null,
    DateOnly? MatchEndDate = null,
    /// <summary>Inicio real del plan/solicitud cuando el bloque es un tramo mensual.</summary>
    DateOnly? FullStartDate = null,
    /// <summary>Fin real del plan/solicitud cuando el bloque es un tramo mensual.</summary>
    DateOnly? FullEndDate = null,
    /// <summary>Posición del tramo dentro del plan que cruza de mes (1..SegmentCount).</summary>
    int SegmentIndex = 1,
    /// <summary>Cuántos tramos mensuales tiene el plan. &gt; 1 = cruza de mes.</summary>
    int SegmentCount = 1,
    string? ConnectId = null,
    int? SolicitudId = null)
{
    /// <summary>El plan/solicitud ocupa días de más de un mes.</summary>
    public bool CrossesMonth => SegmentCount > 1;
}

/// <summary>Días con saldo FIFO que vencen en un mes de la ventana visible.</summary>
public sealed record VacationMatrizExpirationDto(int Year, int Month, decimal Days);

/// <summary>Tramo de vencimiento FIFO de un mes: fecha exacta, días que vencen y lo que sigue sin cubrir.</summary>
public sealed record VacationMatrizRiskExpirationDto(
    DateOnly Date,
    decimal Days,
    decimal RemainingDays,
    /// <summary>Nivel del tramo: <c>critico</c> (vence en menos de 3 meses) o <c>alerta</c> (4-6 meses).</summary>
    string Level = "critico",
    /// <summary>
    /// True cuando el tramo representa deuda histórica (vencidos/acumulados) y no un vencimiento
    /// legal real. La <see cref="Date"/> es solo la fecha de imputación al mes, no un vencimiento.
    /// </summary>
    bool IsHistorical = false);

/// <summary>
/// Desglose de riesgo de un colaborador en un mes. La cobertura se calcula sobre los tramos FIFO
/// (fecha de vencimiento), no sobre el mes calendario de la vacación: un plan de noviembre puede
/// cubrir un vencimiento de enero y se refleja en el riesgo de enero.
/// </summary>
public sealed record VacationMatrizRiskDetailDto(
    int EmployeeId,
    string FullName,
    /// <summary>Días que vencen en el mes para este colaborador.</summary>
    decimal ExpiringDays,
    /// <summary>Vencimiento más próximo del mes (el primero que aún tiene días sin cubrir).</summary>
    DateOnly ExpirationDate,
    /// <summary>Días cubiertos por cualquier plan (locales + solicitudes en Buk).</summary>
    decimal PlannedDays,
    /// <summary>Días cubiertos por solicitudes que ya existen en Buk.</summary>
    decimal BukDays,
    /// <summary>Días que siguen sin planificar.</summary>
    decimal RemainingDays,
    /// <summary>Tramos FIFO del mes; nunca null para las filas que produce el servicio.</summary>
    IReadOnlyList<VacationMatrizRiskExpirationDto>? Expirations = null,
    /// <summary>Parte de <see cref="ExpiringDays"/> que es deuda histórica (no un vencimiento real).</summary>
    decimal HistoricalDays = 0)
{
    public IReadOnlyList<VacationMatrizRiskExpirationDto> Tranches => Expirations ?? [];

    /// <summary>El colaborador arrastra deuda histórica en este mes.</summary>
    public bool HasHistorical => HistoricalDays > 0m;

    /// <summary>Vencimiento legal real más próximo, excluyendo la deuda histórica.</summary>
    public DateOnly? NextRealExpiration => Tranches
        .Where(tranche => !tranche.IsHistorical)
        .Select(tranche => (DateOnly?)tranche.Date)
        .FirstOrDefault();

    /// <summary><c>cubierto</c>, <c>parcial</c> o <c>sin_cubrir</c>.</summary>
    public string Status => BukDays >= ExpiringDays
        ? "cubierto"
        : PlannedDays >= ExpiringDays ? "parcial" : "sin_cubrir";
}

/// <summary>
/// Riesgo remanente de un mes: días que vencen (riesgo total), días cubiertos por planes
/// (<see cref="CoveredDays"/>) y por solicitudes ya subidas a Buk (<see cref="BukCoveredDays"/>).
/// La cobertura se asigna FIFO contra los vencimientos y SOLO cuentan los planes/solicitudes cuyo
/// goce termina a más tardar la fecha de vencimiento del tramo: planificar después de la fecha
/// crítica no cubre el riesgo. Los días vencidos y acumulados se imputan al mes actual.
/// </summary>
public sealed record VacationMatrizMonthRiskDto(
    int Year,
    int Month,
    decimal ExpiringDays,
    decimal CoveredDays,
    decimal RemainingDays,
    /// <summary>Días cubiertos por solicitudes que ya existen en Buk (subconjunto de <see cref="CoveredDays"/>).</summary>
    decimal BukCoveredDays = 0,
    /// <summary>Desglose por colaborador con riesgo en el mes (drill-down de la cabecera).</summary>
    IReadOnlyList<VacationMatrizRiskDetailDto>? Details = null,
    /// <summary>Días que vencen entre 4 y 6 meses (amarillo informativo: no rompen el SLA rojo).</summary>
    decimal DaysAlerta = 0,
    /// <summary>Parte de <see cref="CoveredDays"/> que cubrió tramos de 4-6 meses.</summary>
    decimal CoveredAlertaDays = 0,
    /// <summary>Parte de <see cref="BukCoveredDays"/> que cubrió tramos de 4-6 meses.</summary>
    decimal BukAlertaDays = 0,
    /// <summary>Parte de <see cref="RemainingDays"/> que corresponde a tramos de 4-6 meses.</summary>
    decimal RemainingAlertaDays = 0,
    /// <summary>Parte de <see cref="ExpiringDays"/> que es deuda histórica (vencidos/acumulados).</summary>
    decimal HistoricalDays = 0)
{
    /// <summary>Desglose por colaborador; nunca null para las filas que produce el servicio.</summary>
    public IReadOnlyList<VacationMatrizRiskDetailDto> RiskDetails => Details ?? [];

    /// <summary>Días que vencen en menos de 3 meses (rojo): el total menos la ventana alta.</summary>
    public decimal ExpiringCriticalDays => ExpiringDays - DaysAlerta;

    /// <summary>Cobertura (planes + Buk) aplicada a los tramos críticos (&lt; 3 meses).</summary>
    public decimal CoveredCriticalDays => CoveredDays - CoveredAlertaDays;

    /// <summary>Cobertura de solicitudes Buk aplicada a los tramos críticos (&lt; 3 meses).</summary>
    public decimal BukCriticalDays => BukCoveredDays - BukAlertaDays;

    /// <summary>Días críticos (&lt; 3 meses) que siguen sin cubrir: solo estos pintan la celda en rojo.</summary>
    public decimal RemainingCriticalDays => RemainingDays - RemainingAlertaDays;

    /// <summary>
    /// <c>sin_riesgo</c>, <c>cubierto</c> (todo tiene solicitud en Buk),
    /// <c>parcial</c> (planificado pero falta subirlo a Buk) o <c>sin_cubrir</c> (faltan días por planificar).
    /// </summary>
    public string Status => ExpiringDays <= 0
        ? "sin_riesgo"
        : BukCoveredDays >= ExpiringDays
            ? "cubierto"
            : CoveredDays >= ExpiringDays ? "parcial" : "sin_cubrir";
}

/// <summary>Cobertura consolidada de un periodo vacacional (C4 + planes locales + Buk pendiente).</summary>
public sealed record VacationPeriodCoverageDto(
    string Label,
    DateOnly Start,
    DateOnly Limit,
    decimal SaldoPeriodo,
    decimal PlanCovered,
    decimal BukCovered,
    decimal Faltante,
    bool EsTrunco,
    bool IsCurrent,
    DateOnly? PeriodStart = null);

public sealed record VacationMatrizRowDto(
    int EmployeeId,
    string FullName,
    string Email,
    bool IsBoss,
    /// <summary>Saldo planificable: exclusivamente los días legales de la Caja A. Los vencidos (Caja B) no se suman.</summary>
    decimal DaysPending,
    DateOnly? NextExpiration,
    bool RequiresAudit,
    bool HasActiveRequests,
    IReadOnlyList<VacationMatrizBlockDto> Blocks,
    IReadOnlyList<VacationMatrizExpirationDto> Expirations,
    /// <summary>Días planificados que CUBREN el riesgo: solo solicitudes/planes cuyo goce termina a más
    /// tardar la fecha de vencimiento del tramo (misma regla que el semáforo de la matriz).</summary>
    decimal DaysPlanned = 0,
    /// <summary>Días que vencen en menos de 3 meses (críticos): es lo que el SLA exige planificar y
    /// lo único que pinta rojo la matriz. Los días "Altos" (4-6 meses) viajan en <see cref="DaysAlerta"/>.</summary>
    decimal DaysPorVencer = 0,
    /// <summary>Vencimiento que limita la planificación: después de esa fecha los días de ese periodo se pierden.</summary>
    DateOnly? LimitExpiration = null,
    /// <summary>Prioridad del colaborador (mismo cálculo que los balances): permite filtrar la matriz por prioridad.</summary>
    string Priority = "normal",
    /// <summary>Riesgo mes a mes de la ventana visible (vencen, cubiertos y faltantes).</summary>
    IReadOnlyList<VacationMatrizMonthRiskDto>? Risks = null,
    /// <summary>Días caducados en la Caja B (<c>legales_vencidas</c>): informativos, NO planificables.</summary>
    decimal DaysVencido = 0,
    /// <summary>Saldo de la bolsa prioritaria que debe consumirse primero.</summary>
    decimal DiasPrioritarios = 0,
    /// <summary>Días prioritarios históricos que Buk ya descontó.</summary>
    decimal DiasHistoricosPrioritarios = 0,
    /// <summary>Vencimiento más próximo de la bolsa prioritaria, si queda saldo.</summary>
    DateOnly? PrioridadVencimiento = null,
    /// <summary>Días acumulados por convenio (última oportunidad antes de perderlos).</summary>
    decimal DiasAcumulados = 0,
    /// <summary>Días "Altos" (4-6 meses): se pintan en amarillo en la matriz; no rompen el SLA.</summary>
    decimal DaysAlerta = 0,
    /// <summary>
    /// Colaborador en su primer periodo (menos de 1 año desde el ingreso). Se muestra en la
    /// Matriz de Empleados; su saldo suele ser trunca y puede requerir adelanto.
    /// </summary>
    bool EsPrimerPeriodo = false,
    /// <summary>Días de trunca que forman parte del saldo disponible.</summary>
    decimal DiasTruncas = 0,
    /// <summary>
    /// True cuando ya no quedan bolsas normales/prioritarias: planificar consume el periodo
    /// en curso (truncas) y por tanto se registra como Adelanto.
    /// </summary>
    bool EsAdelanto = false,
    /// <summary>
    /// Días cubiertos por planes locales y solicitudes aún no aprobadas por Buk, cuyo goce termina
    /// a más tardar la fecha de vencimiento del tramo. Confirmado y Gozado no suman porque Buk ya
    /// descontó ese saldo.
    /// </summary>
    decimal CoberturaMeta = 0m,
    /// <summary>Parte de <see cref="CoberturaMeta"/> cubierta por planes locales (sin Buk).</summary>
    decimal PlanCoveredDays = 0m,
    /// <summary>Parte de <see cref="CoberturaMeta"/> cubierta por solicitudes Buk no aprobadas.</summary>
    decimal BukCoveredDays = 0m,
    /// <summary>Días de riesgo que siguen sin cobertura (DiasEnRiesgo âˆ’ CoberturaMeta).</summary>
    decimal RemainingDays = 0m,
    /// <summary>Cobertura por periodo vacacional; nunca null para las filas que produce el servicio.</summary>
    IReadOnlyList<VacationPeriodCoverageDto>? PeriodCoverage = null,
    /// <summary>Descuadres o solicitudes huérfanas que requieren revisión en Conciliación.</summary>
    int PendingConciliations = 0,
    /// <summary>Cobertura total de planificación: planes locales + conciliaciones válidas.</summary>
    decimal PlanningCoveredDays = 0m,
    /// <summary>Días de planes locales todavía sin conciliación.</summary>
    decimal LocalUnconciliatedDays = 0m,
    /// <summary>Días de planes locales reconocidos por una conciliación válida con BUK.</summary>
    decimal ConciliatedBukDays = 0m,
    /// <summary>Días que faltan para la meta de planificación según la política central.</summary>
    decimal PendingPlanningDays = 0m,
    string? BossName = null,
    IReadOnlyList<VacationPlanBucketDto>? PlanningBuckets = null,
    decimal ReservasAprobadas = 0m,
    decimal SaldoDisponible = 0m)
{
    /// <summary>Cobertura por periodo; nunca null para las filas que produce el servicio.</summary>
    public IReadOnlyList<VacationPeriodCoverageDto> PeriodsCoverage => PeriodCoverage ?? [];

    /// <summary>Saldo total devengado: bolsa normal + prioritaria.</summary>
    public decimal SaldoDevengado => DaysPending + DiasPrioritarios;

    /// <summary>Días que superan el tope de acumulación (30 días).</summary>
    public decimal DiasExcedidos => Math.Max(0m, SaldoDevengado - 30m);

    /// <summary>Meta de planificación: el mayor entre días en riesgo y exceso sobre el tope de 30.</summary>
    public decimal MetaPlanificacion => Math.Max(DiasEnRiesgo, DiasExcedidos);

    /// <summary>Días de la meta que todavía no tienen cobertura.</summary>
    public decimal FaltanteMeta => Math.Max(0m, MetaPlanificacion - CoberturaMeta);

    /// <summary>Excedente que todavía no está cubierto por un plan.</summary>
    public decimal ExcedenteSinCubrir => Math.Max(0m, DiasExcedidos - DaysPlanned);

    /// <summary>Días que faltan por planificar: saldo pendiente menos lo ya planificado.</summary>
    public decimal DaysRemaining => Math.Max(0, DaysPending - DaysPlanned);

    /// <summary>Saldo Caja A (normales/truncas) sin vencimiento dentro de los próximos 6 meses.</summary>
    public decimal DiasDisponibles => Math.Max(0m, DaysPending - DaysPorVencer - DaysAlerta);

    /// <summary>
    /// Saldo total de Buk como lo ve la matriz: Vencidos + Acumulados + Por Vencer (&lt; 3 meses)
    /// + Por Vencer (4-6 meses) + Disponibles/Truncas. La suma del desglose del popover es exacta.
    /// </summary>
    public decimal SaldoTotalBuk => DaysVencido + DiasAcumulados + DaysPorVencer + DaysAlerta + DiasDisponibles;

    /// <summary>
    /// Días en riesgo para la meta: vencidos + acumulados + por vencer (&lt; 3 meses) +
    /// tramos "Altos" (4-6 meses), aunque estos últimos no tengan columna en la ventana visible.
    /// </summary>
    public decimal DiasEnRiesgo => DaysVencido + DiasAcumulados + DaysPorVencer + DaysAlerta;

    /// <summary>Pendientes por planificar según el SLA: (Vencidos + Acumulados + Por Vencer) âˆ’ Días Planificados.</summary>
    public decimal PendientesPorPlanificar => Math.Max(0, DiasEnRiesgo - DaysPlanned);

    /// <summary>Deuda histórica prioritaria: días vencidos más acumulados por convenio.</summary>
    public decimal DiasVencidosNecesidad => VacationNeedRules.Overdue(DaysVencido, DiasAcumulados);

    /// <summary>Días próximos a vencer dentro del horizonte de planificación (críticos + altos).</summary>
    public decimal DiasProximosVencerNecesidad => VacationNeedRules.Upcoming(DaysPorVencer, DaysAlerta);

    /// <summary>
    /// Necesidad bruta bajo la política Carry: Días vencidos + Días próximos a vencer.
    /// No incluye truncas ni saldos disponibles fuera del horizonte.
    /// </summary>
    public decimal NecesidadRiesgo => VacationNeedRules.Gross(DaysVencido, DiasAcumulados, DaysPorVencer, DaysAlerta);

    /// <summary>
    /// Días por planificar: necesidad bruta menos la cobertura válida ya existente
    /// (planes locales y solicitudes Buk conciliadas). Nunca negativo.
    /// </summary>
    public decimal PorPlanificar => VacationNeedRules.Pending(NecesidadRiesgo, CoberturaMeta);

    /// <summary>Riesgo por mes; nunca null para las filas que produce el servicio.</summary>
    public IReadOnlyList<VacationMatrizMonthRiskDto> MonthlyRisks => Risks ?? [];

    /// <summary>Días de riesgo que siguen sin cubrir en toda la ventana.</summary>
    public decimal UncoveredRiskDays => MonthlyRisks.Sum(risk => risk.RemainingDays);
}

/// <summary>
/// Celda mensual de la matriz de devengo. En el mes actual el saldo proyectado es el saldo
/// oficial de Buk (ya incluye el devengo diario y los días tomados a la fecha). En los meses
/// futuros parte del saldo anterior, suma el devengo mensual completo y resta solo los días aún
/// no descontados por Buk (planes locales y solicitudes pendientes).
/// </summary>
public sealed record VacationMatrizAccrualCellDto(
    int Year,
    int Month,
    /// <summary>Saldo al inicio del mes.</summary>
    decimal StartingBalance,
    /// <summary>Días ganados: diario a la fecha en el mes actual; mensual completo en meses futuros.</summary>
    decimal EarnedDays,
    /// <summary>Días tomados en el mes: planes locales + solicitudes de Buk, en días calendario.</summary>
    decimal TakenDays,
    /// <summary>Subconjunto de <see cref="TakenDays"/> que todavía no descuenta el saldo FIFO.</summary>
    decimal PendingTakenDays,
    /// <summary>Saldo proyectado al cierre del mes.</summary>
    decimal ProjectedBalance,
    /// <summary>Exceso acumulado sobre el tope de 30 días; no implica tomarlo todo en el mes.</summary>
    decimal AccrualNeedDays,
    bool IsCurrentMonth,
    /// <summary>Días que el consumo del mes tomó primero de la bolsa prioritaria.</summary>
    decimal PriorityConsumedDays = 0)
{
    public bool NeedsAccrual => AccrualNeedDays > 0;
}

/// <summary>
/// Fila de la matriz de devengo: el equilibrio mensual de un colaborador.
/// El tope de acumulación es 30 días; la necesidad de devengo es el exceso del saldo
/// proyectado sobre ese tope.
/// </summary>
public sealed record VacationMatrizAccrualRowDto(
    int EmployeeId,
    string FullName,
    string Email,
    bool IsBoss,
    decimal CurrentBalance,
    decimal AnnualVacationDays,
    decimal MonthlyAccrualDays,
    DateOnly? HireDate,
    /// <summary>Menos de 1 año de antigüedad: el devengo del mes se prorratea.</summary>
    bool IsProportional,
    string SeniorityLabel,
    /// <summary>Tope de acumulación (30 días).</summary>
    decimal TargetBalance,
    IReadOnlyList<VacationMatrizAccrualCellDto> Months,
    /// <summary>Saldo de la bolsa prioritaria que se consume antes de la normal.</summary>
    decimal DiasPrioritarios = 0,
    /// <summary>Días prioritarios históricos que Buk ya descontó.</summary>
    decimal DiasHistoricosPrioritarios = 0)
{
    /// <summary>Exceso del mes en curso sobre el tope; 0 si no hay exceso.</summary>
    public decimal CurrentNeedDays =>
        Months.FirstOrDefault(cell => cell.IsCurrentMonth)?.AccrualNeedDays ?? 0;

    /// <summary>Saldo proyectado al cierre de la ventana visible.</summary>
    public decimal ProjectedFinalBalance =>
        Months.Count == 0 ? CurrentBalance : Months[^1].ProjectedBalance;
}

/// <summary>
/// Fila de la Matriz de Adelantos: colaboradores en su primer periodo (aún no cumplen el año y
/// su campo Ganadas es 0, porque no tienen un periodo completo ganado). No entran en la Matriz
/// de Riesgo ni en la de Devengo; aquí se les sigue por separado.
/// </summary>
public sealed record VacationMatrizAdelantoRowDto(
    int EmployeeId,
    string FullName,
    string Email,
    bool IsBoss,
    DateOnly? HireDate,
    string SeniorityLabel,
    /// <summary>Días ganados de periodos completos: 0 identifica al colaborador en su primer periodo.</summary>
    decimal Ganadas,
    /// <summary>Devengo proporcional acumulado a la fecha (1/12 de día por día trabajado en el periodo en curso).</summary>
    decimal Truncos,
    /// <summary>Días ya gozados antes de cumplir el periodo: todo consumo del primer periodo es adelanto.</summary>
    decimal Adelantadas,
    /// <summary>Días comprometidos en planes/solicitudes aún no gozados dentro de la ventana visible.</summary>
    decimal Proyectadas,
    /// <summary>Saldo disponible: Truncos âˆ’ Adelantadas âˆ’ Proyectadas. Negativo: debe días al siguiente periodo.</summary>
    decimal Disponible)
{
    /// <summary>Ya gozó días de adelanto (sin periodo completo ganado).</summary>
    public bool TieneAdelantos => Adelantadas > 0m;

    /// <summary>El consumo supera los truncos devengados: saldo negativo.</summary>
    public bool SaldoNegativo => Disponible < 0m;
}

public sealed record VacationMatrizDto(
    IReadOnlyList<VacationMatrizMonthDto> Months,
    IReadOnlyList<VacationMatrizRowDto> Rows,
    /// <summary>Matriz de devengo (equilibrio mensual y acumulación): solo colaboradores con más de un periodo. Puede venir vacía.</summary>
    IReadOnlyList<VacationMatrizAccrualRowDto>? AccrualRows = null,
    /// <summary>Matriz de adelantos: colaboradores en su primer periodo (sin año cumplido, Ganadas = 0).</summary>
    IReadOnlyList<VacationMatrizAdelantoRowDto>? AdelantoRows = null)
{
    public IReadOnlyList<VacationMatrizAccrualRowDto> DevengoRows => AccrualRows ?? [];

    public IReadOnlyList<VacationMatrizAdelantoRowDto> AdelantosRows => AdelantoRows ?? [];
}

/// <summary>Periodo vacacional con su estado en lenguaje natural para el detalle del colaborador.</summary>
public sealed record VacationPeriodResumenDto(
    int PeriodId,
    string AnioPeriodo,
    decimal DiasGanados,
    decimal DiasGozados,
    decimal Saldo,
    DateOnly? VenceEl,
    bool EsProporcional,
    string Estado,
    string? Definicion = null,
    bool EsNoVencible = false,
    bool EsVencidasPorBuk = false,
    /// <summary>Clasificación por días del periodo: <c>normal</c>, <c>por_vencer</c> o <c>vencido</c>.</summary>
    string Clasificacion = "normal",
    /// <summary>Remanente de un periodo normal ya transferido a la Caja B.</summary>
    bool EsTransferido = false,
    /// <summary>Desglose auditable de solicitudes que consumieron este periodo.</summary>
    IReadOnlyList<VacationFifoAllocationDto>? Allocations = null,
    /// <summary>Bolsa del ledger: prioritaria, normal, compra o trunca.</summary>
    string TipoBolsa = "normal");

/// <summary>
/// Una fila de <c>Vacaciones_LedgerFinal</c> (C4) para la auditoría FIFO del detalle del colaborador:
/// muestra exactamente cómo se compone su saldo, periodo por periodo y bolsa por bolsa.
/// </summary>
public sealed record VacationLedgerRowDto(
    int LedgerId,
    string Periodo,
    /// <summary>Bolsa del ledger: <c>Legales</c>, <c>Legales_Vencidas</c> o <c>Legales_Acumuladas</c>.</summary>
    string Tipo,
    decimal Ganadas,
    decimal Tomadas,
    decimal Vencidas,
    decimal Truncas,
    decimal Acumuladas,
    decimal Saldo,
    DateOnly? MaximoGoce,
    DateOnly? InicioPeriodo = null,
    DateOnly? FinPeriodo = null,
    decimal Compensadas = 0m);

/// <summary>Composición operativa calculada en servidor desde el Ledger oficial V2.</summary>
/// <summary>Resumen explicativo de un colaborador para el drawer de saldos.</summary>
public sealed record VacationColaboradorResumenDto(
    int EmployeeId,
    string Nombre,
    string Email,
    string? Cargo,
    string? Area,
    DateOnly? FechaIngreso,
    decimal DiasDisponibles,
    decimal DiasProximosAVencer,
    DateOnly? FechaVencimientoProxima,
    int? DiasFaltantesParaVencer,
    decimal DiasVencidos,
    decimal DiasAcumulando,
    IReadOnlyList<VacationPeriodResumenDto> Periodos,
    IReadOnlyList<VacationRequestDto> Solicitudes,
    decimal DiasCriticos = 0,
    string NivelRiesgo = "normal",
    /// <summary>Stock exacto de <c>legales</c> en Buk.</summary>
    decimal? BukLegales = null,
    /// <summary>Stock exacto de <c>legales_vencidas</c> en Buk.</summary>
    decimal? BukLegalesVencidas = null,
    /// <summary>Caja A mostrada: stock <c>legales</c> de Buk (o el local si aún no se sincronizó).</summary>
    decimal CajaADisponible = 0,
    /// <summary>Caja B mostrada: stock <c>legales_vencidas</c> de Buk (o el local si aún no se sincronizó).</summary>
    decimal CajaBDisponible = 0,
    /// <summary>Î£ físicas Def-16 âˆ’ stock de Buk. Si es distinto de cero: alerta de descuadre, nunca un ajuste inventado.</summary>
    decimal? DescuadreCajaB = null,
    /// <summary>Saldo disponible de la bolsa prioritaria.</summary>
    decimal DiasPrioritarios = 0,
    /// <summary>Saldo disponible de la bolsa normal.</summary>
    decimal DiasNormales = 0,
    /// <summary>Saldo disponible de la bolsa trunca.</summary>
    decimal DiasTruncas = 0,
    /// <summary>Días prioritarios históricos que Buk ya descontó.</summary>
    decimal DiasHistoricosPrioritarios = 0,
    /// <summary>Vencimiento más próximo de la bolsa prioritaria, si queda saldo.</summary>
    DateOnly? PrioridadVencimiento = null,
    /// <summary>Días acumulados por convenio: última oportunidad antes de perderlos.</summary>
    decimal DiasAcumulados = 0,
    /// <summary>Detalle contable protegido; solo se entrega a usuarios con permisos de auditoría vacacional.</summary>
    IReadOnlyList<VacationLedgerRowDto>? Ledger = null,
    VacationPlanContextDto? ComposicionOficial = null,
    /// <summary>Saldo disponible calculado desde la evidencia sincronizada de earned_vacations; null si no es inequívoca.</summary>
    decimal? BukSaldoDisponible = null,
    /// <summary>Reservas aprobadas únicas imputadas a cuentas del Histórico Final.</summary>
    decimal ReservasAprobadas = 0m,
    /// <summary>Saldo disponible de las cuentas operativas tras reservas aprobadas y retenciones.</summary>
    decimal SaldoDisponible = 0m)
{
    public decimal TotalBuk => (BukLegales ?? CajaADisponible) + (BukLegalesVencidas ?? CajaBDisponible);

    public decimal TotalLedger => DiasPrioritarios + DiasNormales + DiasTruncas;

    /// <summary>Filas del Historial Corregido visibles en la pestaña de Auditoría (FIFO).</summary>
    public IReadOnlyList<VacationLedgerRowDto> LedgerRows => Ledger ?? [];

    /// <summary>Días en riesgo que el motor FIFO consume primero: vencidos + acumulados + por vencer.</summary>
    public decimal DiasEnRiesgo => DiasVencidos + DiasAcumulados + DiasProximosAVencer;

    /// <summary>La diferencia es histórica (Buk ya descontó esos días), no un error de sincronización.</summary>
    public bool EsReconciliacionHistorica => DiasHistoricosPrioritarios > 0;

    /// <summary>La última sincronización no cerró contra Buk: mostrar alerta, no parchear.</summary>
    public bool HayDescuadre => DescuadreCajaB is { } delta && delta != decimal.Zero;
}

public interface IVacationSettingsService
{
    VacationSettingsDto Current { get; }

    Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default);
}

/// <summary>
/// Consultas del portal Control de Vacaciones. Salvo que unrestricted=true
/// (SystemAdmin/RRHH), el alcance se limita al árbol jerárquico del jefe (CTE recursivo).
/// </summary>
public interface IVacationTeamService
{
    /// <summary>
    /// Política efectiva de días vencidos para planificación: Carry permite consumirlos;
    /// Freeze los excluye y los deja como regularización. Es la misma regla que usa el motor
    /// de clasificación, no una copia en la UI.
    /// </summary>
    ExpiredDaysPolicy EffectiveExpiredDaysPolicy { get; }

    Task<VacationDashboardDto> GetDashboardAsync(int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken = default);

    /// <summary>Indica si el empleado objetivo es el jefe o un subordinado activo de su árbol.</summary>
    Task<bool> IsInScopeAsync(int bossEmployeeId, int employeeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ids del ámbito autorizado de un jefe: su árbol operativo más él mismo. Se usa para filtrar
    /// consultas globales cuando el usuario no es administrador/RRHH.
    /// </summary>
    Task<IReadOnlyCollection<int>> GetScopedEmployeeIdsAsync(int bossEmployeeId, CancellationToken cancellationToken = default);

    Task<VacationDashboardDto> GetDashboardAsync(int bossEmployeeId, bool unrestricted, VacationDashboardFilterDto filter, CancellationToken cancellationToken = default);

    /// <summary>Áreas, cargos y grupos disponibles dentro del equipo del jefe para filtrar el dashboard.</summary>
    Task<VacationDashboardFiltersDto> GetDashboardFiltersAsync(int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<VacationBalanceDto>> GetBalancesAsync(int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken = default);
    void InvalidateBalances(int bossEmployeeId, bool unrestricted);

    Task<IReadOnlyList<VacationRequestDto>> GetTeamRequestsAsync(
        int bossEmployeeId,
        bool unrestricted,
        string? status,
        DateOnly? startFrom,
        DateOnly? startTo,
        string? employee = null,
        CancellationToken cancellationToken = default);

    /// <summary>Solicitudes Buk pendientes y su relación informativa con planes, en una consulta de lectura por lote.</summary>
    Task<IReadOnlyList<VacationPendingPlanningRequestDto>> GetPendingPlanningRequestsAsync(
        int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken = default);

    /// <summary>FIFO de un colaborador. Devuelve null si está fuera del alcance del jefe.</summary>
    Task<EmployeeVacationDto?> GetMemberPeriodsAsync(int bossEmployeeId, int targetEmployeeId, bool unrestricted, CancellationToken cancellationToken = default);

    /// <summary>Resumen explicativo (datos + periodos + solicitudes) de un colaborador del equipo.</summary>
    Task<VacationColaboradorResumenDto?> GetColaboradorResumenAsync(int bossEmployeeId, int targetEmployeeId, bool unrestricted, CancellationToken cancellationToken = default, bool includeAudit = true);

    /// <summary>Filas de Vacaciones_LedgerFinal con saldo pendiente distinto de cero (selector de periodos).</summary>
    Task<IReadOnlyList<VacationLedgerRowDto>> GetLedgerSaldoPeriodosAsync(int bossEmployeeId, int targetEmployeeId, bool unrestricted, CancellationToken cancellationToken = default);

    /// <summary>Diagnóstico C4/fraccionamiento y alternativas sin persistencia, limitado al colaborador autorizado.</summary>
    Task<VacationPlanningAvailabilityDto?> SimularDisponibilidadAsync(int bossEmployeeId, int targetEmployeeId, DateOnly start, DateOnly end, bool unrestricted, int? excludePlanId = null, CancellationToken cancellationToken = default, int? excludeVacationId = null);

    /// <summary>
    /// Registra un plan del jefe en Planificacion_Vacaciones (estado "Pendiente") para un colaborador del equipo.
    /// Pasa a "Confirmado" cuando Buk trae una solicitud del colaborador con las mismas fechas.
    /// </summary>
    Task<VacationPlanResult> PlanificarAsync(int bossEmployeeId, int targetEmployeeId, DateOnly start, DateOnly end, bool unrestricted, string? observaciones = null, string? createdByEmail = null, CancellationToken cancellationToken = default, IReadOnlyList<VacationPlanningAllocationLeg>? allocation = null, bool deferIndicatorSnapshots = false);

    /// <summary>Registra un Plan de Pares: crea dos tramos con el mismo Connect_Id en una sola transacción.</summary>
    Task<VacationPlanResult> PlanificarConjuntoAsync(int bossEmployeeId, int targetEmployeeId, DateOnly start1, DateOnly end1, DateOnly start2, DateOnly end2, bool unrestricted, string? observaciones = null, string? createdByEmail = null, CancellationToken cancellationToken = default, bool deferIndicatorSnapshots = false);

    /// <summary>Actualiza las fechas y observaciones de un plan "Pendiente" del equipo; los confirmados no se editan.</summary>
    Task<VacationPlanResult> ActualizarPlanAsync(int bossEmployeeId, int planId, DateOnly start, DateOnly end, bool unrestricted, string? observaciones = null, CancellationToken cancellationToken = default, IReadOnlyList<VacationPlanningAllocationLeg>? allocation = null, bool deferIndicatorSnapshots = false);

    /// <summary>Actualiza los dos tramos de un Plan de Pares en una sola transacción.</summary>
    Task<VacationPlanResult> ActualizarConjuntoAsync(int bossEmployeeId, int planId, DateOnly start1, DateOnly end1, DateOnly start2, DateOnly end2, bool unrestricted, string? observaciones = null, CancellationToken cancellationToken = default, bool deferIndicatorSnapshots = false);

    /// <summary>Borrado lógico de un plan "Pendiente": exige motivo y conserva la fila para auditoría.</summary>
    Task<VacationPlanResult> EliminarPlanAsync(int bossEmployeeId, int planId, bool unrestricted, string? motivo = null, CancellationToken cancellationToken = default, bool deferIndicatorSnapshots = false);

    /// <summary>
    /// Recalcula los snapshots de indicadores (proyecciones derivadas) del colaborador para el rango
    /// indicado. Es una actualización diferible: el plan ya quedó confirmado antes de llamarla.
    /// </summary>
    Task RefreshIndicatorSnapshotsAsync(int employeeId, DateOnly desde, DateOnly hasta, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ajusta las fechas de un plan para que coincidan exactamente con una solicitud de Buk
    /// (resuelve una desviación parcial o total) y lo deja "Confirmado".
    /// </summary>
    Task<VacationPlanResult> AjustarPlanASolicitudAsync(
        int bossEmployeeId,
        int planId,
        int vacationId,
        bool unrestricted,
        CancellationToken cancellationToken = default,
        IReadOnlyList<VacationPlanningAllocationLeg>? allocation = null);

    /// <summary>
    /// Asocia un plan y una solicitud con fechas idénticas sin recalcular ni mover el plan.
    /// Se usa para el emparejamiento manual cuando existen varias coincidencias posibles.
    /// </summary>
    Task<VacationPlanResult> EmparejarPlanConSolicitudAsync(
        int bossEmployeeId,
        int planId,
        int vacationId,
        bool unrestricted,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Crea un plan "Confirmado" a partir de una solicitud de Buk que no tenía plan asociado
    /// (solicitud huérfana), usando las mismas fechas.
    /// </summary>
    Task<VacationPlanResult> VincularSolicitudAMatrizAsync(
        int bossEmployeeId,
        int vacationId,
        bool unrestricted,
        string? createdByEmail = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<VacationPlanningAllocationLeg>? allocation = null);

    /// <summary>Matriz de planificación: empleado × próximos 4 meses con bloques Buk/Plan/Consolidado y vencimientos.</summary>
    /// <param name="targetEmployeeId">
    /// Si se indica, la matriz se calcula solo para ese colaborador (evita procesar a todo el equipo
    /// en operaciones individuales como el guardado o el cálculo de ritmo).
    /// </param>
    Task<VacationMatrizDto> GetMatrizAsync(int bossEmployeeId, bool unrestricted, int horizonMonths = 4, CancellationToken cancellationToken = default, int? targetEmployeeId = null);

    /// <summary>Consulta la misma matriz oficial sin ejecutar la reconciliación de planes.</summary>
    Task<VacationMatrizDto> GetMatrizConsultaAsync(int bossEmployeeId, bool unrestricted, int horizonMonths = 4, CancellationToken cancellationToken = default, int? targetEmployeeId = null, IReadOnlyCollection<int>? includedEmployeeIds = null);

    /// <summary>
    /// Desglose FIFO (solo lectura sobre C4) de <paramref name="dias"/> días que se planificarían para
    /// el colaborador: cuántos caerían en Vencidas, Acumuladas, Por Vencer (&lt; 3 meses) y
    /// Disponibles/Truncas, en ese orden de consumo.
    /// </summary>
    Task<VacationPlanFifoBreakdownDto> GetPlanFifoBreakdownAsync(int employeeId, decimal dias, CancellationToken cancellationToken = default);

    /// <summary>
    /// Contexto del modal de planificación: bolsas del saldo con su vencimiento, días ya planificados
    /// y días en riesgo. Devuelve null si el colaborador no está al alcance del jefe.
    /// </summary>
    Task<VacationPlanContextDto?> GetPlanContextAsync(int bossEmployeeId, int targetEmployeeId, bool unrestricted, CancellationToken cancellationToken = default, int horizonMonths = 4);
}

