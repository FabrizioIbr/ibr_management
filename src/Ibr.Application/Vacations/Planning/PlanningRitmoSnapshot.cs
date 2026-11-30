namespace Ibr.Application.Vacations.Planning;

/// <summary>
/// Bloque existente que el motor descuenta de S. Los planes propios son oficiales;
/// una solicitud Buk sin plan queda marcada como no oficial.
/// </summary>
public sealed record ExistenteRitmo(
    DateOnly Inicio,
    DateOnly Fin,
    int? Id = null,
    string Origen = "Plan",
    bool EsOficial = true);

public sealed record RitmoSnapshot(
    int SBrutoCents,
    int ExistenteCents,
    int NetoCents,
    IReadOnlyList<ExistenteRitmo> Existentes);
