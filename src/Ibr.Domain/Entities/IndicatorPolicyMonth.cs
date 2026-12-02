namespace Ibr.Domain.Entities;

/// <summary>
/// Vigencia mensual de la política de días vencidos usada por Indicadores y Planificación.
/// Tabla <c>Indicadores_PoliticaVencidos</c>. La fecha de vigencia es siempre el primer día
/// de un mes: no existen cambios intramensuales.
/// </summary>
public class IndicatorPolicyMonth
{
    public int PolicyId { get; set; }

    /// <summary>Primer día del mes desde el que aplica la política.</summary>
    public DateOnly EffectiveFrom { get; set; }

    /// <summary><c>C</c> = Carry; <c>F</c> = Freeze.</summary>
    public string Policy { get; set; } = IndicatorPolicyCode.Carry;

    public DateTime CreatedAt { get; set; }

    public string? CreatedBy { get; set; }

    public string? Note { get; set; }
}

public static class IndicatorPolicyCode
{
    public const string Carry = "C";
    public const string Freeze = "F";

    public static readonly string[] All = [Carry, Freeze];
}
