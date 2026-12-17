namespace Ibr.Application.Vacations.Indicators;

/// <summary>Opción de agrupación tipada para componentes Radzen.</summary>
public sealed record IndicatorGroupOptionDto(string Key, string Label);

/// <summary>
/// Pendiente operativo calculado desde disponibilidad vigente. La cobertura aprobada ya está
/// descontada del saldo disponible; solo se resta la planificación local aún no incorporada.
/// La brecha del ciclo no participa porque incluye coberturas que pueden ser consumos contables.
/// </summary>
public static class IndicatorOperationalPending
{
    public static decimal Calculate(decimal saldoDisponible, decimal planificacionLocalVigente) =>
        Math.Max(0m, Math.Max(0m, saldoDisponible) - Math.Max(0m, planificacionLocalVigente));
}

/// <summary>Mes que se quiere ver: es el <b>mes de vencimiento</b> de los días analizados.</summary>
public sealed record IndicatorQuery(int Anio, int Mes, string CicloHito = "operativo", DateOnly? FechaFotografia = null);

public sealed record IndicatorPhotoOption(
    string Key,
    string Label,
    string CicloHito,
    DateOnly? FechaFotografia,
    DateOnly FechaProgramada,
    DateOnly FechaReferencia,
    DateTime? FechaCapturaUtc,
    string Estado,
    bool Finalizada);

/// <summary>Opción del selector de mes, armada con los snapshots que existen.</summary>
public sealed record IndicatorMonthOption(
    int Anio,
    int Mes,
    string Label,
    bool Cerrado,
    /// <summary>Hay al menos una fila de snapshot para ese mes.</summary>
    bool HasData = true)
{
    public string Key => $"{Anio:D4}-{Mes:D2}";
}

/// <summary>
/// Fila del detalle. Las métricas de riesgo solo consideran los días que vencen en el período;
/// las <c>*Total</c> son la gestión general (todo el saldo, con o sin riesgo).
/// </summary>
public sealed record IndicatorEmployeeRowDto(
    int EmployeeId,
    string FullName,
    string Email,
    string? Area,
    string? Cargo,
    decimal Necesario,
    decimal Planificado,
    decimal Registrado,
    decimal Ejecutado,
    decimal PlanificadoTotal,
    decimal RegistradoTotal,
    decimal EjecutadoTotal,
    decimal CortadoPorVencimiento,
    decimal RegistradoSinPlan,
    bool EsGoceNormal,
    decimal SinVencimiento = 0,
    /// <summary>Necesidad de días ganados (vista días ganados).</summary>
    decimal NecesidadDiasGanados = 0,
    /// <summary>Saldo pendiente de riesgo al momento del cálculo.</summary>
    decimal SaldoRiesgo = 0,
    /// <summary>Saldo elegible de días ganados (sin truncos ni vencidos congelados).</summary>
    decimal SaldoDiasGanados = 0,
    /// <summary>
    /// Cobertura única del riesgo: unión de plan local y solicitud BUK conciliada.
    /// Se deriva del snapshot como <c>Necesario − Remanente</c>; nunca es una suma simple.
    /// </summary>
    decimal CoberturaRiesgo = 0,
    decimal NecesarioVencido = 0,
    decimal NecesarioPorVencer = 0,
    decimal CoberturaVencidos = 0,
    decimal CoberturaPorVencer = 0,
    decimal NecesarioOperativoCarry = 0)
{
    /// <summary>Estructura vigente del maestro consultada por EmployeeID.</summary>
    public string? Empresa { get; init; }
    public string? Departamento { get; init; }
    public string? Jefe { get; init; }
    public int? JefeEmployeeId { get; init; }

    /// <summary>Riesgo remanente del mes: vence y no tiene cobertura única.</summary>
    public decimal Remanente => Math.Max(0, Necesario - CoberturaRiesgo);

    /// <summary>Días gozados sin riesgo: después del vencimiento o de saldo que no vence.</summary>
    public decimal EjecutadoNormal => Math.Max(0, EjecutadoTotal - Ejecutado);

    /// <summary>Saldo que no es riesgo del período (disponible).</summary>
    public decimal Disponible => SinVencimiento;

    /// <summary>Torta completa: días por vencer + días disponibles.</summary>
    public decimal SaldoTotal => Necesario + SinVencimiento;

    /// <summary>Alias de compatibilidad.</summary>
    public decimal DiasTotales => SaldoTotal;

    /// <summary>Cobertura del riesgo: unión exacta de plan local + solicitud BUK conciliada.</summary>
    public decimal PorcentajeCobertura => Share(CoberturaRiesgo, Necesario);

    public decimal PorcentajeEjecutado => Share(Ejecutado, Necesario);

    /// <summary>Cobertura de la torta completa: plan local + registrado BUK / saldo total.</summary>
    public decimal PorcentajeCoberturaSaldo => Share(PlanificadoTotal + RegistradoTotal, SaldoTotal);

    /// <summary>
    /// Estado del colaborador, en el lenguaje del negocio: si mitiga todo su riesgo pasa a
    /// <c>cubierto</c>; si ya no tiene días por vencer, a <c>normal</c>.
    /// </summary>
    public string Estado => Necesario <= 0
        ? "normal"
        : CoberturaRiesgo <= 0 ? "critico"
        : PorcentajeCobertura >= 80 ? "cubierto"
        : PorcentajeCobertura >= 50 ? "parcial"
        : "riesgo";

    public string EstadoLabel => Estado switch
    {
        "normal" => "Normal",
        "critico" => "Crítico",
        "cubierto" => "Cubierto",
        "parcial" => "Parcial",
        _ => "En riesgo"
    };

    private static decimal Share(decimal part, decimal total) =>
        total <= 0 ? 0 : Math.Min(100, decimal.Round(part / total * 100, 1));
}

/// <summary>Totales del mes en las dos dimensiones.</summary>
public sealed record IndicatorTotalsDto(
    decimal Necesario,
    decimal Planificado,
    decimal Registrado,
    decimal Ejecutado,
    decimal PlanificadoTotal,
    decimal RegistradoTotal,
    decimal EjecutadoTotal,
    decimal CortadoPorVencimiento,
    decimal RegistradoSinPlan,
    int Colaboradores,
    decimal SinVencimiento = 0,
    decimal NecesidadDiasGanados = 0,
    decimal SaldoRiesgo = 0,
    decimal SaldoDiasGanados = 0,
    /// <summary>Cobertura única del riesgo: suma de <c>Necesario − Remanente</c> por colaborador.</summary>
    decimal CoberturaRiesgo = 0)
{
    public decimal NecesarioVencido { get; init; }

    public decimal NecesarioPorVencer { get; init; }

    public decimal CoberturaVencidos { get; init; }

    public decimal CoberturaPorVencer { get; init; }

    /// <summary>Necesidad bajo Carry; incluye acumulaciones protegidas fuera del denominador gerencial.</summary>
    public decimal NecesarioOperativoCarry { get; init; }

    /// <summary>Días que vencen en el mes: base del embudo de riesgo.</summary>
    public decimal TotalRiesgo => Necesario;

    /// <summary>Saldo que no es riesgo del período (disponible).</summary>
    public decimal Disponible => SinVencimiento;

    /// <summary>Torta completa del equipo: días por vencer + días disponibles.</summary>
    public decimal SaldoTotal => Necesario + SinVencimiento;

    /// <summary>Alias de compatibilidad.</summary>
    public decimal DiasTotales => SaldoTotal;

    /// <summary>Riesgo remanente: vence y no tiene cobertura única.</summary>
    public decimal Remanente => Math.Max(0, Necesario - CoberturaRiesgo);

    /// <summary>Gozado sin riesgo (después del vencimiento o de saldo que no vence).</summary>
    public decimal EjecutadoNormal => Math.Max(0, EjecutadoTotal - Ejecutado);

    public decimal PorcentajePlanificado => Share(Planificado);

    public decimal PorcentajeRegistrado => Share(Registrado);

    public decimal PorcentajeEjecutado => Share(Ejecutado);

    /// <summary>Cobertura de la torta completa: plan local + registrado BUK / saldo total.</summary>
    public decimal PorcentajeCoberturaSaldo =>
        SaldoTotal <= 0 ? 0 : Math.Min(100, decimal.Round(Math.Max(PlanificadoTotal, RegistradoTotal) / SaldoTotal * 100, 1));

    /// <summary>Qué parte de lo gozado fue sin riesgo (saldo normal).</summary>
    public decimal PorcentajeEjecutadoNormal =>
        EjecutadoTotal <= 0 ? 0 : Math.Min(100, decimal.Round(EjecutadoNormal / EjecutadoTotal * 100, 1));

    /// <summary>Cobertura del embudo = qué parte del riesgo del mes ya tiene plan local o registro BUK.</summary>
    public decimal PorcentajeCobertura => Share(CoberturaRiesgo);

    private decimal Share(decimal part) =>
        Necesario <= 0 ? 0 : Math.Min(100, decimal.Round(part / Necesario * 100, 1));
}

/// <summary>Caso 2: colaboradores sin riesgo en el mes que igual descansan.</summary>
public sealed record GoceNormalSummaryDto(decimal DiasPlanificados, decimal DiasEjecutados, int Colaboradores);

/// <summary>
/// Colaborador sin días por vencer en el mes consultado, pero con riesgo en un mes posterior.
/// Sirve para explicar que no desapareció del equipo: su vencimiento cae en otro mes.
/// </summary>
public sealed record FutureRiskItemDto(
    int EmployeeId,
    string FullName,
    int Anio,
    int Mes,
    decimal Dias);

/// <summary>Rango de meses solicitado por la vista de proyección.</summary>
public sealed record IndicatorRangeQuery(DateOnly Desde, DateOnly Hasta);

/// <summary>
/// Celda de un colaborador para un mes del rango. <c>PlanificadoTotal</c> y <c>RegistradoTotal</c>
/// reflejan la actividad del mes (igual que la matriz); <c>PlanificadoRiesgo</c> y
/// <c>RegistradoRiesgo</c> son la porción que cubre el riesgo y alimentan los porcentajes.
/// </summary>
public sealed record IndicatorProjectionCellDto(
    int Anio,
    int Mes,
    decimal Necesario,
    decimal PlanificadoRiesgo,
    decimal RegistradoRiesgo,
    decimal PlanificadoTotal,
    decimal RegistradoTotal,
    decimal EjecutadoTotal,
    decimal NecesidadDiasGanados = 0,
    decimal SaldoRiesgo = 0,
    decimal SaldoDiasGanados = 0,
    /// <summary>Cobertura única del riesgo (unión de plan local + solicitud BUK conciliada).</summary>
    decimal CoberturaRiesgo = 0)
{
    /// <summary>Días que vencen y no tienen cobertura única; nunca negativo.</summary>
    public decimal Pendiente => Math.Max(0, Necesario - CoberturaRiesgo);
}

/// <summary>Totales de un mes del rango.</summary>
public sealed record IndicatorProjectionMonthDto(
    int Anio,
    int Mes,
    string Label,
    decimal Necesario,
    decimal PlanificadoRiesgo,
    decimal RegistradoRiesgo,
    decimal PlanificadoTotal,
    decimal RegistradoTotal,
    decimal EjecutadoTotal,
    decimal NecesidadDiasGanados = 0,
    decimal SaldoRiesgo = 0,
    decimal SaldoDiasGanados = 0,
    /// <summary>Cobertura única del riesgo del mes.</summary>
    decimal CoberturaRiesgo = 0)
{
    public string Key => $"{Anio:D4}-{Mes:D2}";

    /// <summary>Días que vencen y no tienen cobertura única; nunca negativo.</summary>
    public decimal Pendiente => Math.Max(0, Necesario - CoberturaRiesgo);
}

/// <summary>Fila del colaborador en la proyección, con una celda por mes del rango.</summary>
public sealed record IndicatorProjectionRowDto(
    int EmployeeId,
    string FullName,
    string Email,
    string? Area,
    IReadOnlyList<IndicatorProjectionCellDto> Cells)
{
    public decimal TotalNecesario => Cells.Sum(cell => cell.Necesario);
    public decimal TotalPlanificado => Cells.Sum(cell => cell.PlanificadoTotal);
    public decimal TotalRegistrado => Cells.Sum(cell => cell.RegistradoTotal);
    public decimal TotalGozado => Cells.Sum(cell => cell.EjecutadoTotal);
    public decimal TotalPlanificadoRiesgo => Cells.Sum(cell => cell.PlanificadoRiesgo);
    public decimal TotalRegistradoRiesgo => Cells.Sum(cell => cell.RegistradoRiesgo);
    public decimal TotalPendiente => Cells.Sum(cell => cell.Pendiente);
    public decimal TotalNecesidadDiasGanados => Cells.Sum(cell => cell.NecesidadDiasGanados);
    public decimal TotalSaldoRiesgo => Cells.Sum(cell => cell.SaldoRiesgo);
    public decimal TotalSaldoDiasGanados => Cells.Sum(cell => cell.SaldoDiasGanados);
    public decimal TotalCoberturaRiesgo => Cells.Sum(cell => cell.CoberturaRiesgo);
}

/// <summary>Segmento del gráfico de composición del período.</summary>
public sealed record IndicatorProjectionSliceDto(string Label, decimal Value);

/// <summary>
/// Resumen transversal por rango de meses. Los porcentajes se calculan con los totales
/// absolutos del rango, nunca promediando los porcentajes de cada mes.
/// </summary>
public sealed record IndicatorProjectionDto(
    DateOnly Desde,
    DateOnly Hasta,
    IReadOnlyList<IndicatorProjectionMonthDto> Months,
    IReadOnlyList<IndicatorProjectionRowDto> Rows)
{
    public decimal TotalNecesario => Months.Sum(month => month.Necesario);
    public decimal TotalPlanificado => Months.Sum(month => month.PlanificadoTotal);
    public decimal TotalRegistrado => Months.Sum(month => month.RegistradoTotal);
    public decimal TotalGozado => Months.Sum(month => month.EjecutadoTotal);
    public decimal TotalPlanificadoRiesgo => Months.Sum(month => month.PlanificadoRiesgo);
    public decimal TotalRegistradoRiesgo => Months.Sum(month => month.RegistradoRiesgo);
    public decimal TotalPendiente => Months.Sum(month => month.Pendiente);
    public decimal TotalNecesidadDiasGanados => Months.Sum(month => month.NecesidadDiasGanados);
    public decimal TotalSaldoRiesgo => Months.Sum(month => month.SaldoRiesgo);
    public decimal TotalSaldoDiasGanados => Months.Sum(month => month.SaldoDiasGanados);
    public decimal TotalCoberturaRiesgo => Months.Sum(month => month.CoberturaRiesgo);

    // KPIs del ciclo completo, siempre sobre la actividad del período (no sobre el riesgo).
    public decimal PorcentajeEjecucion => Share(TotalRegistrado, TotalPlanificado);
    public decimal PorcentajeGoce => Share(TotalGozado, TotalRegistrado);
    public decimal PorcentajeConversion => Share(TotalGozado, TotalPlanificado);

    /// <summary>Cobertura única que todavía no se registró en BUK.</summary>
    public decimal BrechaRegistro => Math.Max(0, TotalCoberturaRiesgo - TotalRegistradoRiesgo);
    public decimal BrechaPlanificacion => TotalPendiente;

    public IReadOnlyList<IndicatorProjectionSliceDto> Composition =>
    [
        new("Gozado / Registrado", TotalRegistradoRiesgo),
        new("Planificado sin Registrar", BrechaRegistro),
        new("Pendiente de Planificar", BrechaPlanificacion)
    ];

    public bool HasData => Months.Count > 0 && Rows.Count > 0;

    private static decimal Share(decimal part, decimal total) =>
        total <= 0 ? 0 : decimal.Round(part / total * 100, 1);
}

public sealed record IndicatorCaptureExceptionDto(
    long ExceptionId,
    int EmployeeId,
    string EmployeeName,
    string TipoExcepcion,
    string Estado,
    string Motivo,
    decimal? DiasConocidos,
    bool DiasIndeterminados,
    string? Periodo,
    string? Bolsa,
    DateOnly? FechaVencimiento);

/// <summary>Todo lo que la vista necesita para un mes.</summary>
public sealed record VacationIndicatorsDto(
    int Anio,
    int Mes,
    bool Cerrado,
    DateTime? ActualizadoEn,
    bool HasData,
    IReadOnlyList<IndicatorMonthOption> Months,
    IReadOnlyList<IndicatorEmployeeRowDto> Rows,
    IndicatorTotalsDto Totales,
    GoceNormalSummaryDto GoceNormal)
{
    public IReadOnlyList<IndicatorCycleMilestoneDto> CycleMilestones { get; init; } = [];
    public IReadOnlyList<IndicatorCycleHistoryDto> CycleHistory { get; init; } = [];
    public IReadOnlyList<IndicatorPhotoOption> Fotografias { get; init; } = [];
    public string? FotografiaSeleccionada { get; init; }
    public IndicatorGoalsDto Objetivos { get; init; } = new(new DateOnly(2026, 12, 1), 100m, 95m, 50m);
    /// <summary>La vista está mostrando un ciclo (apertura/cierre/avance) en lugar del operativo.</summary>
    public bool CycleView { get; init; }
    /// <summary>El ciclo consultado ya tiene su fotograf��a de cierre.</summary>
    public bool CycleClosed { get; init; }
    public int UniversoEsperado { get; init; }
    public int UniversoEvaluado { get; init; }
    public int UniversoIndeterminado { get; init; }
    public int UniversoExcluidoJustificado { get; init; }
    public int IngresosFuturosExcluidos { get; init; }
    public bool EsProvisional { get; init; }
    public IReadOnlyList<IndicatorCaptureExceptionDto> Excepciones { get; init; } = [];
    public decimal CoberturaUniverso => UniversoEsperado <= 0
        ? 0
        : decimal.Round(UniversoEvaluado / (decimal)UniversoEsperado * 100, 1);
    public decimal PorcentajeConversion => Totales.PorcentajeEjecutado;

    /// <summary>
    /// Colaboradores que no tienen riesgo en el mes consultado pero sí en un mes posterior.
    /// Se toma el vencimiento más cercano de cada uno para no repetir el mismo nombre.
    /// </summary>
    public IReadOnlyList<FutureRiskItemDto> FutureRisk { get; init; } = [];

    /// <summary>Colaboradores con días por vencer en el período: los que entran al embudo.</summary>
    public int RiskCount => Rows.Count(row => row.Necesario > 0);
}

public sealed record IndicatorCycleMilestoneDto(
    string Code,
    string Label,
    DateOnly? FechaReferencia,
    decimal Necesidad,
    decimal Planificado,
    decimal Registrado,
    bool Capturado,
    DateOnly? FechaProgramada = null,
    DateTime? FechaCapturaUtc = null,
    string Estado = "Pendiente");

/// <summary>Ciclo gerencial para el selector y la evolución de la necesidad congelada.</summary>
public sealed record IndicatorCycleHistoryDto(
    int Anio,
    int Mes,
    string Label,
    decimal Necesidad,
    bool Cerrado);

