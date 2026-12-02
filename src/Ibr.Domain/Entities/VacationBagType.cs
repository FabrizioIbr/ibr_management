namespace Ibr.Domain.Entities;

/// <summary>Valores de <c>Vacaciones_Periodos.TipoBolsa</c>.</summary>
public static class VacationBagType
{
    /// <summary>Días vencidos o acumulados: se consumen primero.</summary>
    public const string Priority = "prioritaria";

    /// <summary>Días normales del periodo.</summary>
    public const string Normal = "normal";

    /// <summary>Días comprados en el periodo (registro de la compra).</summary>
    public const string Purchase = "compra";

    /// <summary>Días proporcionales (truncas).</summary>
    public const string Truncated = "trunca";
}
