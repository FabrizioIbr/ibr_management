using Ibr.Domain.Entities;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Clasifica una fila de <c>Vacaciones_ApiBuk</c> en la bolsa de C4 usando el catálogo dinámico
/// de definiciones de Buk. Ya no existe whitelist de DefinitionID (8, 12, 16): se leen TODAS las
/// definiciones y la regla es:
/// <list type="bullet">
///   <item><c>proportional = true</c> → bolsa Truncas.</item>
///   <item>Tipo de solicitud de vencidas (id 11 en el feed de solicitudes; código
///   <c>legales_vencidas</c> en el catálogo) o nombre con "vencida" → bolsa Legales_Vencidas.</item>
///   <item>Cualquier otra definición (Def-8 general, Def-12 tiempo parcial, Def-9/10/13,
///   administrativos…) → bolsa Legales (normal/disponible).</item>
/// </list>
/// Compatibilidad: si el catálogo aún no tiene la definición (fila antigua o sync incompleto),
/// Def-16 sigue tratándose como vencida.
/// </summary>
internal static class BukDefinitionBag
{
    public const string Legales = "Legales";
    public const string Vencidas = "Vencidas";
    public const string Truncas = "Truncas";

    public static string Of(int? definitionId, bool isProportional, VacationDefinition? definition)
    {
        if (isProportional) return Truncas;

        if (definition is null)
            return definitionId == VacationDefinition.DefinicionLegalesVencidasId ? Vencidas : Legales;

        if (definition.EsVencidasPorBuk
            || ContainsVencida(definition.Name)
            || ContainsVencida(definition.VacationTypeName))
            return Vencidas;

        return Legales;
    }

    private static bool ContainsVencida(string? value) =>
        value is not null && value.Contains("vencida", StringComparison.OrdinalIgnoreCase);
}
