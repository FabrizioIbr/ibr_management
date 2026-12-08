namespace Ibr.Application.Remuneraciones;

/// <summary>
/// Previsualización de una operación de compra o convenio. Es estrictamente de lectura: reutiliza
/// las mismas validaciones que la confirmación, pero no escribe ni genera movimientos.
/// </summary>
public sealed record RemuneracionSimulacionDto(
    string Kind,
    int EmployeeId,
    string Period,
    decimal DiasGanados,
    decimal DiasGozados,
    decimal DiasComprados,
    decimal DiasAcumulados,
    decimal SaldoActual,
    decimal SaldoProyectado,
    decimal Diferencia,
    bool EsElegible,
    string Elegibilidad,
    IReadOnlyList<string> Advertencias,
    IReadOnlyList<ConflictoPlanificacionDto> ConflictosPlanificacion);

/// <summary>Reserva/planificación aprobada que quedaría sin cobertura tras la operación.</summary>
public sealed record ConflictoPlanificacionDto(
    int VacationId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal DiasReservados,
    decimal DiasSinCobertura,
    string Detalle);

public static class RemuneracionSimulacionKind
{
    public const string Compra = "Compra";
    public const string Convenio = "Convenio";
}

/// <summary>
/// Clasificación de una operación histórica (compra/compensación/acumulación) frente al Ledger V2.
/// Nunca es una orden de contabilización: es un diagnóstico para revisión de Remuneraciones.
/// </summary>
public static class DiagnosticoHistoricoEstado
{
    public const string Contabilizada = "Ya contabilizada";
    public const string PendienteVinculacion = "Pendiente de vinculación";
    public const string PendienteImputacion = "Pendiente de imputación";
    public const string PosibleDuplicidad = "Posible duplicidad";
    public const string DiferenciaFuentes = "Diferencia entre fuentes";
    public const string EvidenciaInsuficiente = "Evidencia insuficiente";
}

public sealed record OperacionHistoricaDiagnosticoDto(
    int MovementId,
    int EmployeeId,
    string? Period,
    string Type,
    string? Bag,
    decimal Days,
    string? ReferenceType,
    int? ReferenceId,
    string? SourceRecordKey,
    string? SourceSystem,
    string? PostingKey,
    string Estado,
    string Detalle,
    string? PeriodoSugerido);

public sealed record ConciliacionHistoricaInput(
    int EmployeeId,
    int MovementId,
    string PeriodoDestino);

/// <summary>
/// Simulación de reimputación de un asiento histórico. Preservar el saldo global no autoriza por sí
/// solo la contabilización: devuelve advertencias para que Remuneraciones confirme con evidencia.
/// </summary>
public sealed record ConciliacionHistoricaSimulacionDto(
    bool PuedeConciliar,
    string Estado,
    string Detalle,
    int MovementId,
    string? PeriodoOrigen,
    string PeriodoDestino,
    decimal SaldoGlobalAntes,
    decimal SaldoGlobalDespues,
    decimal Diferencia,
    IReadOnlyList<string> Advertencias);
