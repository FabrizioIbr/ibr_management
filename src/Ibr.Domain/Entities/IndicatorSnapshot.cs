namespace Ibr.Domain.Entities;

/// <summary>
/// Foto mensual del embudo de planificación de un colaborador (tabla <c>Indicadores_Snapshot_Mensual</c>).
/// El mes es el <b>período evaluado</b>: solo los días que vencen dentro de ese mes calendario,
/// más la gestión general de todos sus días.
/// </summary>
public class IndicatorSnapshot
{
    public int SnapshotId { get; set; }

    public short Anio { get; set; }

    public byte Mes { get; set; }

    /// <summary>Hito inmutable del ciclo: operativo, linea-base, planificacion, buk o definitiva.</summary>
    public string CicloHito { get; set; } = "operativo";

    /// <summary>Versión del cálculo preservada en el histórico.</summary>
    public short VersionCalculo { get; set; } = 1;

    /// <summary>Versión de la captura/fotografía para permitir más de una evaluación auditable.</summary>
    public short CapturaVersion { get; set; } = 1;

    /// <summary>True cuando la fotografía se publicó con excepciones explícitas.</summary>
    public bool EsProvisional { get; set; }

    /// <summary>Fecha local peruana de referencia del hito.</summary>
    public DateOnly? FechaReferencia { get; set; }

    /// <summary>Mes/hito de la fotografía; null en V1, apertura y cierre únicos.</summary>
    public DateOnly? FechaFotografia { get; set; }

    public int EmployeeId { get; set; }

    // Foto organizacional: el área o el jefe cambian con el tiempo y el histórico debe seguir filtrándose.
    public int? AreaId { get; set; }

    public int? CargoId { get; set; }

    public int? BossEmployeeId { get; set; }

    /// <summary>Necesidad de días por vencer (Riesgo).</summary>
    public decimal DiasNecesarios { get; set; }

    public decimal DiasNecesariosVencidos { get; set; }

    public decimal DiasNecesariosPorVencer { get; set; }

    /// <summary>Saldo que vence entre la línea base y el inicio del horizonte oficial.</summary>
    public decimal DiasNecesariosTransicion { get; set; }

    /// <summary>Necesidad bajo Carry, incluida acumulación protegida; informativa y fuera del denominador crítico.</summary>
    public decimal DiasNecesariosOperativoCarry { get; set; }

    public decimal DiasCubiertosVencidos { get; set; }

    public decimal DiasCubiertosPorVencer { get; set; }

    /// <summary>
    /// Necesidad de días ganados: saldo elegible de apertura (sin truncos ni vencidos
    /// congelados). La columna física histórica conserva el nombre Devengo.
    /// </summary>
    public decimal DiasNecesariosDevengo { get; set; }

    /// <summary>Saldo pendiente de riesgo al momento del cálculo.</summary>
    public decimal DiasSaldoRiesgo { get; set; }

    /// <summary>
    /// Saldo elegible de días ganados al momento del cálculo: excluye truncos y vencidos
    /// congelados por política. La columna física histórica conserva el nombre Devengo.
    /// </summary>
    public decimal DiasSaldoDevengo { get; set; }

    /// <summary>Política mensual aplicada: <c>C</c> (Carry) o <c>F</c> (Freeze).</summary>
    public string? PoliticaVencidos { get; set; }

    /// <summary>Vencidos legales excluidos por Freeze (auditoría interna, no se muestra).</summary>
    public decimal DiasExcluidosPolitica { get; set; }

    /// <summary>Truncos excluidos de la necesidad y del saldo de indicadores (auditoría interna).</summary>
    public decimal DiasTruncosExcluidos { get; set; }

    /// <summary>Días con plan local que vencen en el mes (dimensión de riesgo).</summary>
    public decimal DiasPlanificados { get; set; }

    /// <summary>Días con solicitud en Buk conciliada de forma exacta (dimensión de riesgo).</summary>
    public decimal DiasRegistrados { get; set; }

    /// <summary>Días gozados antes del vencimiento (dimensión de riesgo).</summary>
    public decimal DiasEjecutados { get; set; }

    /// <summary>Días planificados totales, con o sin vencimiento (gestión general / pasivo laboral).</summary>
    public decimal DiasPlanificadosTotal { get; set; }

    /// <summary>Días registrados totales en Buk, con o sin vencimiento.</summary>
    public decimal DiasRegistradosTotal { get; set; }

    /// <summary>Días gozados totales (riesgo + normal).</summary>
    public decimal DiasEjecutadosTotal { get; set; }

    /// <summary>Días planificados/registrados que cayeron después del vencimiento del saldo.</summary>
    public decimal DiasCortadosPorVencimiento { get; set; }

    /// <summary>Días solicitados en Buk sin plan local (no entran al embudo, pero se informan).</summary>
    public decimal DiasRegistradosSinPlan { get; set; }

    /// <summary>
    /// Días de saldo que no son riesgo del mes (disponibles): incluye los que no vencen y los
    /// que vencen en meses posteriores. Saldo total = <see cref="DiasNecesarios"/> + este valor.
    /// </summary>
    public decimal DiasSinVencimiento { get; set; }

    /// <summary>
    /// Riesgo remanente: días que vencen y no tienen cobertura única (plan local + BUK conciliado).
    /// Cobertura exacta = DiasNecesarios − SaldoDisponible.
    /// </summary>
    public decimal SaldoDisponible { get; set; }

    public int PlanesTotal { get; set; }

    public int PlanesExactos { get; set; }

    public int PlanesParciales { get; set; }

    public int PlanesPendientes { get; set; }

    public int SolicitudesRegistradas { get; set; }

    /// <summary>
    /// Caso 2: sin días por vencer pero con días planificados o gozados. Se excluye del embudo de
    /// riesgo y se reporta como "goce normal" para demostrar que el colaborador sí descansa.
    /// </summary>
    public bool EsGoceNormal { get; set; }

    /// <summary>True cuando el mes ya cerró: la foto no se vuelve a escribir.</summary>
    public bool Cerrado { get; set; }

    public DateTime? FechaCierre { get; set; }

    /// <summary>cron | manual | backfill</summary>
    public string OrigenCalculo { get; set; } = "cron";

    public DateTime ActualizadoEn { get; set; }

    public Employee Employee { get; set; } = null!;
}
