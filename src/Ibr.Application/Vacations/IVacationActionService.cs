namespace Ibr.Application.Vacations;

/// <summary>
/// Acciones en lenguaje natural que generan movimientos en el libro de vacaciones. Cada acción
/// devuelve una frase de efecto clara para mostrarla al usuario.
/// </summary>
public interface IVacationActionService
{
    Task<VacationActionEffectDto> RegistrarVencimientoAsync(
        VacationExpireActionInput input,
        CancellationToken cancellationToken = default);

    Task<VacationActionEffectDto> MarcarAcumuladosAsync(
        VacationAccumulateActionInput input,
        CancellationToken cancellationToken = default);

    Task<VacationActionEffectDto> RegistrarCompraAsync(
        VacationPurchaseActionInput input,
        CancellationToken cancellationToken = default);

    Task<VacationActionEffectDto> CorregirGanadasAsync(
        VacationEarnedCorrectionActionInput input,
        CancellationToken cancellationToken = default);
}

public sealed record VacationActionEffectDto(
    string Action,
    string Effect,
    int? MovementId = null);

public sealed record VacationExpireActionInput(
    int EmployeeId,
    string Period,
    decimal Days,
    DateOnly Date,
    string Actor,
    string? Motivo = null);

public sealed record VacationAccumulateActionInput(
    int EmployeeId,
    string Period,
    decimal Days,
    DateOnly Date,
    string Actor,
    string? Motivo = null);

public sealed record VacationPurchaseActionInput(
    int EmployeeId,
    string Period,
    decimal Days,
    DateOnly Date,
    int AcuerdoCompraId,
    string Actor,
    string? Motivo = null);

public sealed record VacationEarnedCorrectionActionInput(
    int EmployeeId,
    string Period,
    decimal NewTotal,
    DateOnly Date,
    string Actor,
    string? Motivo = null);

/// <summary>Petición genérica que emite la UI de acciones naturales.</summary>
public sealed record VacationActionUiRequest(
    string Kind,
    string Period,
    decimal Days,
    decimal NewTotal,
    int? AcuerdoCompraId);

public static class VacationActionKind
{
    public const string Vencidos = "Vencidos";
    public const string Acumulados = "Acumulados";
    public const string Compra = "Compra";
    public const string CorregirGanadas = "CorregirGanadas";
}
