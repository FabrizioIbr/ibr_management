namespace Ibr.Application.Vacations.Indicators;

/// <summary>Mes calendario sin día: se usa para agrupar por mes de vencimiento y por mes de reporte.</summary>
public readonly record struct YearMonth(int Year, int Month) : IComparable<YearMonth>
{
    public static YearMonth Of(DateOnly date) => new(date.Year, date.Month);

    public static YearMonth Of(DateTime date) => new(date.Year, date.Month);

    public DateOnly FirstDay => new(Year, Month, 1);

    public YearMonth AddMonths(int months) => Of(FirstDay.AddMonths(months));

    public int CompareTo(YearMonth other) =>
        Year != other.Year ? Year.CompareTo(other.Year) : Month.CompareTo(other.Month);

    public static bool operator <(YearMonth left, YearMonth right) => left.CompareTo(right) < 0;

    public static bool operator >(YearMonth left, YearMonth right) => left.CompareTo(right) > 0;

    public static bool operator <=(YearMonth left, YearMonth right) => left.CompareTo(right) <= 0;

    public static bool operator >=(YearMonth left, YearMonth right) => left.CompareTo(right) >= 0;

    public override string ToString() => $"{Year:D4}-{Month:D2}";
}

/// <summary>
/// Tramo de saldo FIFO elegible para indicadores: días disponibles y cuándo vencen
/// (null = no vence). <paramref name="AlwaysRisk"/> marca los días gestionables que
/// entran al riesgo con independencia de su fecha (vencidos en Carry, acumulados por
/// convenio). <paramref name="IgnoreExpirationCutoff"/> permite consumirlos en el FIFO
/// aunque su vencimiento original ya haya pasado.
/// </summary>
public sealed record FifoSlice(
    decimal Days,
    DateOnly? Expiration,
    bool AlwaysRisk = false,
    bool IgnoreExpirationCutoff = false,
    string? Period = null,
    string? BagType = null,
    int? LedgerId = null,
    string? EmploymentLinkId = null,
    string? EarningPeriodId = null,
    bool IsProtectedAccumulation = false);

public sealed record IndicatorNeedBreakdown(
    int LedgerId,
    string Period,
    string BagType,
    string? EmploymentLinkId,
    string? EarningPeriodId,
    DateOnly Expiration,
    decimal OverdueDays,
    decimal UpcomingDays,
    decimal TransitionDays);

/// <summary>Plan local que aún no tiene solicitud en Buk.</summary>
/// <param name="IsMirror">
/// True para planes generados automáticamente desde una solicitud de Buk (<c>BukEspejo</c>).
/// No representan planificación local del aprobador y no deben sumar en la etapa «Planificado».
/// </param>
public sealed record FunnelPlan(
    int PlanId,
    DateOnly Start,
    DateOnly End,
    DateTime RegisteredAt,
    bool IsMirror = false);

/// <summary>Solicitud de Buk vigente (nunca rechazada ni marcada para auditoría).</summary>
/// <param name="MatchedExact">True si un plan local tiene exactamente las mismas fechas.</param>
/// <param name="MatchedPlanId">Plan local que la originó, si existe (exacto o parcial).</param>
public sealed record FunnelRequest(
    int VacationId,
    DateOnly Start,
    DateOnly End,
    string Status,
    DateTime RegisteredAt,
    bool MatchedExact,
    int? MatchedPlanId);

/// <summary>
/// Asignación real del motor FIFO usada por el indicador. Si una solicitud se parte entre
/// periodos, hay una fila por periodo y el indicador no vuelve a repartir los días.
/// </summary>
public sealed record FunnelAllocation(
    int RequestId,
    DateOnly AllocationStart,
    DateOnly AllocationEnd,
    DateOnly? Expiration,
    decimal Days,
    int? LedgerId = null,
    string? BagType = null,
    bool IsProtectedAccumulation = false,
    DateOnly? EffectiveMovementDate = null,
    bool AlwaysRisk = false,
    string? Period = null,
    string? VinculoLaboralId = null,
    string? EarningPeriodId = null);

/// <summary>Porción asignada por FIFO con su bolsa y período de origen.</summary>
public sealed record FifoSliceAllocation(FifoSlice Slice, decimal Days);

/// <summary>Insumos del embudo para un colaborador.</summary>
/// <param name="HorizonDays">
/// Ventana de riesgo: días que vencen desde el mes evaluado hasta <c>HorizonDays</c> después.
/// El plan/solicitud se imputa por mes calendario, pero el riesgo es el saldo que vence dentro
/// de esta ventana (puede incluir diciembre/enero en el reporte de noviembre).
/// </param>
/// <param name="Allocations">
/// Trazabilidad del motor FIFO. Cuando viene, el "Ejecutado" del indicador sale de estas
/// asignaciones y no de un segundo reparto interno.
/// </param>
public sealed record FunnelInput(
    YearMonth ReportMonth,
    DateOnly Today,
    IReadOnlyList<FifoSlice> Slices,
    IReadOnlyList<FunnelPlan> Plans,
    IReadOnlyList<FunnelRequest> Requests,
    int HorizonDays = 90,
    IReadOnlyList<FunnelAllocation>? Allocations = null,
    int HorizonMonths = 0,
    bool RequireExactBukMatch = true,
    DateOnly? NeedReferenceDate = null);

/// <summary>
/// Resultado del embudo por colaborador, en dos dimensiones.
/// <para>
/// <b>Riesgo</b>: <c>Necesario</c> es la suma de días del FIFO <b>con vencimiento</b> dentro de
/// la ventana de alerta; es un subconjunto del saldo. <c>Planificado</c>, <c>Registrado</c> y
/// <c>Ejecutado</c> son solo la porción que cubre ese riesgo.
/// </para>
/// <para>
/// <b>Gestión general</b>: <c>SinVencimiento</c> es el resto del saldo (disponible, aunque tenga
/// vencimiento en meses posteriores) y los totales (<c>*Total</c>) incluyen riesgo + disponible.
/// </para>
/// </summary>
public sealed record FunnelEntry(
    decimal Necesario,
    decimal Planificado,
    decimal Registrado,
    decimal Ejecutado,
    decimal PlanificadoTotal,
    decimal RegistradoTotal,
    decimal EjecutadoTotal,
    decimal CortadoPorVencimiento,
    decimal RegistradoSinPlan,
    decimal SinVencimiento,
    int PlanesTotal,
    int PlanesExactos,
    int PlanesParciales,
    int PlanesPendientes,
    int SolicitudesRegistradas,
    /// <summary>Cobertura única del riesgo (unión de plan local + solicitud BUK conciliada).</summary>
    decimal CoberturaRiesgo = 0)
{
    public decimal NecesarioVencido { get; init; }

    public decimal NecesarioPorVencer { get; init; }

    public decimal CoberturaVencidos { get; init; }

    public decimal CoberturaPorVencer { get; init; }

    public decimal NecesarioTransicion { get; init; }

    /// <summary>Necesidad Carry operativa, que incluye acumulaciones protegidas fuera del denominador gerencial.</summary>
    public decimal NecesarioOperativoCarry { get; init; }

    public IReadOnlyList<IndicatorNeedBreakdown> NeedBreakdown { get; init; } = [];

    /// <summary>Días que vencen en el mes evaluado.</summary>
    public decimal TotalRiesgo => Necesario;

    /// <summary>Saldo que no es riesgo del período: torta completa menos riesgo.</summary>
    public decimal Disponible => SinVencimiento;

    /// <summary>Torta completa: días por vencer + días disponibles.</summary>
    public decimal SaldoTotal => Necesario + SinVencimiento;

    /// <summary>
    /// Saldo elegible para indicadores: no incluye truncos ni vencidos congelados por política.
    /// Es la base de la perspectiva «Días ganados».
    /// </summary>
    public decimal SaldoElegible => Necesario + SinVencimiento;

    /// <summary>
    /// Riesgo remanente del mes: lo que vence y todavía no tiene cobertura única (unión de plan
    /// local y solicitud BUK conciliada). Se acota a cero.
    /// </summary>
    public decimal Remanente => Math.Max(0, Necesario - CoberturaRiesgo);

    /// <summary>Días gozados después del vencimiento o sin riesgo (Ejecutado total − ejecutado en riesgo).</summary>
    public decimal EjecutadoNormal => Math.Max(0, EjecutadoTotal - Ejecutado);

    /// <summary>Sin riesgo en el mes, pero con gestión: entra en la dimensión general, no en el embudo.</summary>
    public bool EsGoceNormal => Necesario <= 0 && (PlanificadoTotal + RegistradoTotal + EjecutadoTotal) > 0;

    /// <summary>Cobertura del riesgo: unión de plan local y solicitud BUK conciliada.</summary>
    public decimal PorcentajeCobertura => Share(CoberturaRiesgo, Necesario);

    public decimal PorcentajeRegistro => Share(Registrado, Necesario);

    public decimal PorcentajeConversion => Share(Ejecutado, Necesario);

    private static decimal Share(decimal part, decimal total) =>
        total <= 0 ? 0 : Math.Min(100, decimal.Round(part / total * 100, 1));
}

/// <summary>Reparto de los días de un rango contra el saldo FIFO.</summary>
public sealed record AllocationResult(
    IReadOnlyDictionary<YearMonth, decimal> ByExpirationMonth,
    decimal WithoutExpiration,
    decimal NotCovered)
{
    public static readonly AllocationResult Empty = new(new Dictionary<YearMonth, decimal>(), 0, 0);

    public IReadOnlyList<FifoSliceAllocation> Trace { get; init; } = [];

    /// <summary>Días que sí quedaron cubiertos por saldo vigente (con o sin vencimiento).</summary>
    public decimal Total => ByExpirationMonth.Values.Sum() + WithoutExpiration;
}
