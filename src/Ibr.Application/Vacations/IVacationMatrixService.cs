namespace Ibr.Application.Vacations;

/// <summary>
/// Matriz de saldos de un empleado, calculada en SOLO LECTURA desde <c>Vacaciones_Movimientos</c> y
/// <c>Solicitud_Asignaciones</c>. No usa LedgerFinal ni ApiBuk.
/// </summary>
public interface IVacationMatrixService
{
    Task<VacationMatrixDto> GetMatrixAsync(int employeeId, CancellationToken cancellationToken = default);
}

public sealed record VacationMatrixDto(
    int EmployeeId,
    string FullName,
    string? DocumentNumber,
    DateOnly AsOf,
    DateOnly? AperturaCutoff,
    IReadOnlyList<VacationMatrixRowDto> Rows,
    decimal TotalSaldo,
    decimal SinJustificar,
    IReadOnlyList<VacationMatrixQualityCaseDto> Quality,
    IReadOnlyList<string> Periods);

/// <summary>Una celda: periodo + bolsa (+ acumulada para Legales_Vencidas).</summary>
public sealed record VacationMatrixRowDto(
    string? Period,
    string Bag,
    bool EsAcumulada,
    decimal Apertura,
    decimal Ganadas,
    decimal Tomadas,
    decimal Compensadas,
    decimal Adelantadas,
    decimal Vencidas,
    decimal Acumuladas,
    decimal Truncas,
    decimal Saldo,
    decimal Asignado,
    decimal Diferencia,
    bool Cuadra,
    bool Excede,
    string? MotivoExceso);

public sealed record VacationMatrixQualityCaseDto(
    int? VacationId,
    string Kind,
    string Detail,
    decimal? Days);
