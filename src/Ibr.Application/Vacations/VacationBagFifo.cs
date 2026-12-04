using System.Globalization;
using System.Text.Json;
using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

/// <summary>
/// Valores de <c>Tipo</c> dentro del JSON de <c>Planificacion_Vacaciones.DesgloseBolsas</c>
/// (regla Opción A: cuatro bolsas).
/// </summary>
public static class VacationPlanBagType
{
    /// <summary>Días vencidos sin convenio (bolsa Def-16 purgada).</summary>
    public const string Vencida = "Vencida";

    /// <summary>Días vencidos rescatados con convenio vigente: se consumen antes que las disponibles.</summary>
    public const string Acumulada = "Acumulada";

    /// <summary>Días legales normales (con periodo completo ganado).</summary>
    public const string Disponible = "Disponible";

    /// <summary>Días truncos adelantados (empleados en su primer año).</summary>
    public const string Adelantada = "Adelantada";

    /// <summary>Días que exceden el saldo de las cuatro bolsas; no hay de qué restar.</summary>
    public const string SinSaldo = "SinSaldo";
}

/// <summary>Una entrada del desglose: cuántos días del plan caen en una bolsa.</summary>
public sealed record VacationBagAllocation(string Tipo, decimal Dias);

/// <summary>Saldo del Historial Final (C4) repartido en las cuatro bolsas.</summary>
public sealed record VacationBagBalance(
    decimal Vencida,
    decimal Acumulada,
    decimal Disponible,
    decimal Adelantada)
{
    public decimal Total => Vencida + Acumulada + Disponible + Adelantada;
}

/// <summary>
/// Motor FIFO de las cuatro bolsas (Opción A). Orden de consumo estricto:
/// <c>Vencida → Acumulada → Disponible → Adelantada</c>. El saldo sale del Historial Final (C4):
/// <list type="bullet">
///   <item><b>Vencida:</b> filas <c>Legales_Vencidas</c> (Def-16) descontando lo rescatado por convenio.</item>
///   <item><b>Acumulada:</b> la columna <c>Acumuladas</c> de esas mismas filas (convenio vigente).</item>
///   <item><b>Disponible:</b> filas <c>Legales</c> con periodo completo ganado (<c>Ganadas &gt; 0</c>).</item>
///   <item><b>Adelantada:</b> filas <c>Legales</c> sin periodo completo (<c>Ganadas = 0</c>): son días
///   truncos gozados por adelantado, propios del primer año.</item>
/// </list>
/// Lo que excede el saldo se registra como <see cref="VacationPlanBagType.SinSaldo"/> para que la
/// suma del desglose iguale siempre los días del plan.
/// </summary>
public static class VacationBagFifo
{
    /// <summary>Clasifica las filas C4 de un empleado en las cuatro bolsas.</summary>
    public static VacationBagBalance FromLedger(IEnumerable<VacationLedgerFinal> rows)
    {
        decimal vencida = 0m, acumulada = 0m, disponible = 0m, adelantada = 0m;

        foreach (var row in rows)
        {
            var saldo = Math.Max(0m, row.PendingBalance);
            var rescatado = Clamp(row.AccumulatedDays, 0m, saldo);

            if (string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.OrdinalIgnoreCase))
            {
                acumulada += rescatado;
                vencida += saldo - rescatado;
            }
            else if (string.Equals(row.BagType, VacationLedgerCategory.LegalesAcumuladas, StringComparison.OrdinalIgnoreCase))
            {
                acumulada += saldo;
            }
            else if (string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase))
            {
                if (row.EarnedDays > 0m) disponible += saldo;
                else adelantada += saldo;
            }
        }

        return new VacationBagBalance(vencida, acumulada, disponible, adelantada);
    }

    /// <summary>
    /// Clasifica una proyección del libro en las mismas cuatro bolsas. Reutiliza la única regla FIFO
    /// para que el disponible calculado desde movimientos y desde C4 sea comparable.
    /// </summary>
    public static VacationBagBalance FromProjection(IEnumerable<VacationLedgerProjectionRow> rows)
    {
        decimal vencida = 0m, acumulada = 0m, disponible = 0m, adelantada = 0m;

        foreach (var row in rows)
        {
            var saldo = Math.Max(0m, row.Saldo);
            var rescatado = Clamp(row.Acumuladas, 0m, saldo);

            if (string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.OrdinalIgnoreCase))
            {
                acumulada += rescatado;
                vencida += saldo - rescatado;
            }
            else if (string.Equals(row.BagType, VacationLedgerCategory.LegalesAcumuladas, StringComparison.OrdinalIgnoreCase))
            {
                acumulada += saldo;
            }
            else if (string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase))
            {
                if (row.Ganadas > 0m) disponible += saldo;
                else adelantada += saldo;
            }
        }

        return new VacationBagBalance(vencida, acumulada, disponible, adelantada);
    }

    /// <summary>Reparte <paramref name="dias"/> sobre el saldo (una sola vez, sin consumir nada).</summary>
    public static IReadOnlyList<VacationBagAllocation> Allocate(decimal dias, VacationBagBalance saldo) =>
        new VacationBagPool(saldo).Take(dias);

    /// <summary>Serie con la que se lee y se escribe la columna <c>DesgloseBolsas</c>.</summary>
    public static string ToJson(IReadOnlyList<VacationBagAllocation> allocations) =>
        JsonSerializer.Serialize(allocations);

    public static IReadOnlyList<VacationBagAllocation> Parse(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? []
            : JsonSerializer.Deserialize<List<VacationBagAllocation>>(json) ?? [];

    /// <summary>Desglose listo para guardar: <c>[{"Tipo":"Vencida","Dias":4},...]</c>.</summary>
    public static string BreakdownJson(decimal dias, VacationBagBalance saldo) => ToJson(Allocate(dias, saldo));

    private static decimal Clamp(decimal value, decimal min, decimal max) =>
        value < min ? min : value > max ? max : value;
}

/// <summary>
/// Reserva mutable del saldo por bolsa. El conciliador y la migración histórica la recorren
/// solicitud por solicitud (orden cronológico) para que el desglose de cada plan reste días
/// reales a las bolsas y no reparta siempre sobre el saldo completo.
/// </summary>
public sealed class VacationBagPool
{
    private decimal _vencida;
    private decimal _acumulada;
    private decimal _disponible;
    private decimal _adelantada;

    public VacationBagPool(VacationBagBalance saldo)
    {
        _vencida = Math.Max(0m, saldo.Vencida);
        _acumulada = Math.Max(0m, saldo.Acumulada);
        _disponible = Math.Max(0m, saldo.Disponible);
        _adelantada = Math.Max(0m, saldo.Adelantada);
    }

    public decimal Vencida => _vencida;
    public decimal Acumulada => _acumulada;
    public decimal Disponible => _disponible;
    public decimal Adelantada => _adelantada;
    public decimal Remaining => _vencida + _acumulada + _disponible + _adelantada;

    /// <summary>Consume días del pool en orden FIFO y devuelve las entradas no vacías del desglose.</summary>
    public IReadOnlyList<VacationBagAllocation> Take(decimal dias)
    {
        var parts = new List<VacationBagAllocation>(5);
        var remaining = Math.Max(0m, dias);
        if (remaining == 0m) return parts;

        Consume(ref _vencida, VacationPlanBagType.Vencida, parts, ref remaining);
        Consume(ref _acumulada, VacationPlanBagType.Acumulada, parts, ref remaining);
        Consume(ref _disponible, VacationPlanBagType.Disponible, parts, ref remaining);
        Consume(ref _adelantada, VacationPlanBagType.Adelantada, parts, ref remaining);

        if (remaining > 0m)
        {
            parts.Add(new VacationBagAllocation(VacationPlanBagType.SinSaldo, Trim(remaining)));
        }

        return parts;
    }

    private static void Consume(
        ref decimal pool,
        string tipo,
        List<VacationBagAllocation> parts,
        ref decimal remaining)
    {
        if (pool <= 0m || remaining <= 0m) return;

        var take = Math.Min(pool, remaining);
        pool -= take;
        remaining -= take;
        parts.Add(new VacationBagAllocation(tipo, Trim(take)));
    }

    /// <summary>Quita ceros sobrantes (27.00 → 27, 2.50 → 2.5) para que el JSON se lea como el ejemplo del negocio.</summary>
    private static decimal Trim(decimal value)
    {
        var rounded = decimal.Round(value, 2, MidpointRounding.AwayFromZero);
        return decimal.Parse(rounded.ToString("0.##", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }
}
