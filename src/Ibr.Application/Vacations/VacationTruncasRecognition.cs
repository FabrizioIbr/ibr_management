using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

/// <summary>
/// Regla contable única para truncas reconocidas. Una trunca es un asiento vigente en la bolsa
/// <c>Truncas</c> cuya semántica sea de trunca, sin importar cómo la haya almacenado el escritor:
/// <list type="bullet">
///   <item><c>Type=Truncas</c>: ajustes manuales, sincronizaciones Buk y sus reversos.</item>
///   <item><c>Type=Ajuste</c> de apertura con componente <c>Opening:Truncas</c>: apertura histórica.</item>
/// </list>
/// Los reversos y anulaciones se resuelven por estado/signo: un reverso vigente se suma con signo
/// opuesto y una anulación no participa. Esta es la misma clasificación que aplica
/// <see cref="VacationLedgerProjector"/> y los motores de cierre.
/// </summary>
public static class VacationTruncasRecognition
{
    public static bool IsTruncaComponent(string? sourceRecordKey) =>
        string.Equals(sourceRecordKey?.Trim(), VacationOpeningComponent.Truncas, StringComparison.OrdinalIgnoreCase);

    public static bool IsRecognizedTrunca(VacationMovement movement)
    {
        ArgumentNullException.ThrowIfNull(movement);
        return string.Equals(movement.State, VacationMovementState.Vigente, StringComparison.Ordinal)
               && IsRecognizedTrunca(
                   movement.Type,
                   movement.Bag,
                   movement.ReferenceType,
                   movement.SourceRecordKey);
    }

    public static bool IsRecognizedTrunca(VacationLedgerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.IsActive
               && IsRecognizedTrunca(entry.Type, entry.Bag, entry.ReferenceType, entry.SourceRecordKey);
    }

    public static bool IsRecognizedTrunca(
        string? type,
        string? bag,
        string? referenceType,
        string? sourceRecordKey)
    {
        if (!string.Equals(bag, VacationMovementBag.Truncas, StringComparison.Ordinal)) return false;
        if (string.Equals(type, VacationMovementType.Truncas, StringComparison.Ordinal)) return true;

        // La apertura histórica se almacena como Ajuste + Apertura + componente Opening:Truncas.
        return string.Equals(type, VacationMovementType.Ajuste, StringComparison.Ordinal)
               && string.Equals(referenceType, VacationMovementReference.Apertura, StringComparison.Ordinal)
               && IsTruncaComponent(sourceRecordKey);
    }

    /// <summary>Suma efectiva con signo de las truncas reconocidas (incluye reversos vigentes).</summary>
    public static decimal SumRecognized(IEnumerable<VacationMovement> movements)
    {
        ArgumentNullException.ThrowIfNull(movements);
        return movements.Where(IsRecognizedTrunca).Sum(movement => movement.Days);
    }
}
