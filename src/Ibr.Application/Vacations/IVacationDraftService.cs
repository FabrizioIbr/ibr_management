namespace Ibr.Application.Vacations;

/// <summary>
/// Borrador de asignación de solicitudes a periodos/bolsas. Persistido por empleado, sin efecto en
/// saldos ni en <c>Vacaciones_Movimientos</c>. Toda escritura pasa por el guard de suplantación.
/// </summary>
public interface IVacationDraftService
{
    Task<VacationDraftBoardDto> GetBoardAsync(int employeeId, CancellationToken cancellationToken = default);

    /// <summary>Reemplaza el borrador del empleado (borra y vuelve a insertar dentro de una transacción).</summary>
    Task<VacationDraftBoardDto> SaveAsync(VacationDraftSaveInput input, CancellationToken cancellationToken = default);

    Task<VacationDraftBoardDto> ClearAsync(
        int employeeId,
        string author,
        CancellationToken cancellationToken = default);
}

public sealed record VacationDraftBoardDto(
    int EmployeeId,
    string FullName,
    string? DocumentNumber,
    DateOnly AsOf,
    IReadOnlyList<VacationDraftRequestDto> Solicitudes,
    IReadOnlyList<VacationDraftLineDto> Borrador,
    IReadOnlyList<VacationDraftCellDto> Celdas,
    IReadOnlyList<VacationDraftWarningDto> Advertencias);

public sealed record VacationDraftRequestDto(
    int VacationId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days,
    string Status,
    IReadOnlyList<VacationDraftSuggestionDto> Sugerencias);

public sealed record VacationDraftSuggestionDto(
    string Bag,
    string? Period,
    decimal Days,
    bool EsAdelantada);

public sealed record VacationDraftLineDto(
    int Id,
    int VacationId,
    string Bag,
    string? Period,
    bool EsAcumulada,
    decimal Days,
    string Author,
    DateTime UpdatedAt);

public sealed record VacationDraftCellDto(
    string? Period,
    string Bag,
    bool EsAcumulada,
    decimal Declarado,
    decimal EnBorrador,
    decimal Diferencia,
    bool Cuadra,
    bool Excede,
    string? MotivoExceso);

public sealed record VacationDraftWarningDto(
    int? VacationId,
    string Kind,
    string Detail);

public sealed record VacationDraftSaveInput(
    int EmployeeId,
    string Author,
    IReadOnlyList<VacationDraftLineInput> Lineas);

public sealed record VacationDraftLineInput(
    int VacationId,
    string Bag,
    string? Period,
    bool EsAcumulada,
    decimal Days);
