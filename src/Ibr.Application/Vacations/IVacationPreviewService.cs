namespace Ibr.Application.Vacations;

/// <summary>
/// Vista previa en memoria de cambios de saldos (ganadas, vencidas, acumulada, compra/compensación,
/// truncas) y de asignaciones. NO escribe en BD: solo alimenta la previsualización del paso 3.
/// </summary>
public interface IVacationPreviewService
{
    Task<VacationPreviewDto> PreviewAsync(VacationPreviewInput input, CancellationToken cancellationToken = default);
}

public sealed record VacationPreviewInput(
    int EmployeeId,
    IReadOnlyList<VacationPreviewChangeInput> Cambios,
    IReadOnlyList<VacationPreviewAllocationInput> Asignaciones);

/// <summary>
/// <c>Kind</c>: <c>Ganadas</c>, <c>Vencidas</c>, <c>Acumulada</c>, <c>Compra</c> o <c>Truncas</c>.
/// </summary>
public sealed record VacationPreviewChangeInput(
    string Kind,
    string? Period,
    string Bag,
    decimal Days,
    bool EsAcumulada = false);

public sealed record VacationPreviewAllocationInput(
    int VacationId,
    string Bag,
    string? Period,
    bool EsAcumulada,
    decimal Days);

public sealed record VacationPreviewDto(
    int EmployeeId,
    string FullName,
    string? DocumentNumber,
    DateOnly AsOf,
    IReadOnlyList<VacationPreviewRowDto> Rows,
    IReadOnlyList<VacationPreviewRequestDto> Solicitudes,
    IReadOnlyList<VacationPreviewEffectDto> Efectos,
    IReadOnlyList<VacationPreviewWarningDto> Advertencias,
    decimal TotalSaldo);

public sealed record VacationPreviewRowDto(
    string? Period,
    string Bag,
    bool EsAcumulada,
    decimal Apertura,
    decimal Ganadas,
    decimal Tomadas,
    decimal Compensadas,
    decimal Vencidas,
    decimal Acumuladas,
    decimal Truncas,
    decimal Saldo,
    decimal Base,
    bool Excede,
    string? MotivoExceso);

public sealed record VacationPreviewRequestDto(
    int VacationId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days,
    IReadOnlyList<VacationDraftSuggestionDto> Sugerencias);

public sealed record VacationPreviewEffectDto(
    string Kind,
    string Description);

public sealed record VacationPreviewWarningDto(
    int? VacationId,
    string Kind,
    string Detail);

public static class VacationPreviewChangeKind
{
    public const string Ganadas = "Ganadas";
    public const string Vencidas = "Vencidas";
    public const string Acumulada = "Acumulada";
    public const string Compra = "Compra";
    public const string Truncas = "Truncas";
}
