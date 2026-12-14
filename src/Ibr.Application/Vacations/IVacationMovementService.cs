namespace Ibr.Application.Vacations;

/// <summary>
/// Libro de movimientos de vacaciones. El saldo no se persiste: se calcula sumando
/// <c>Dias</c> de los movimientos vigentes por empleado, periodo y bolsa.
/// Convención de signos en <c>docs/decisiones/006-signos-movimientos.md</c>.
/// </summary>
public interface IVacationMovementService
{
    /// <summary>Saldo calculado del empleado, desglosado por periodo y bolsa.</summary>
    Task<VacationMovementBalanceDto> GetBalanceAsync(int employeeId, CancellationToken cancellationToken = default);

    /// <summary>Registra días ganados (suma) en una bolsa/periodo.</summary>
    Task<VacationMovementDto> RegistrarDevengoAsync(VacationAccrualInput input, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ajusta las truncas reconocidas de un vínculo/período con un delta firmado. Es idempotente
    /// por <c>PostingKey</c> y no toca la bolsa Legales.
    /// </summary>
    Task<VacationMovementDto> RegistrarTruncaAjusteAsync(
        VacationTruncaInput input,
        CancellationToken cancellationToken = default);

    /// <summary>Registra el único Goce de una solicitud (resta).</summary>
    Task<VacationMovementDto> RegistrarGoceAsync(VacationGoceInput input, CancellationToken cancellationToken = default);

    /// <summary>Registra un traspaso como par de filas con la misma referencia (neto cero).</summary>
    Task<VacationMovementPairDto> RegistrarTraspasoAsync(VacationTransferInput input, CancellationToken cancellationToken = default);

    /// <summary>Registra el vencimiento Legales -> Legales_Vencidas como par de filas (neto cero).</summary>
    Task<VacationMovementPairDto> RegistrarVencimientoAsync(VacationExpirationInput input, CancellationToken cancellationToken = default);

    /// <summary>Registra una compensación (resta) exclusivamente en Legales.</summary>
    Task<VacationMovementDto> RegistrarCompensacionAsync(VacationCompensationInput input, CancellationToken cancellationToken = default);

    /// <summary>
    /// Anula lógicamente un asiento (nunca lo borra): exige motivo y autor. Deja de sumar al saldo
    /// pero permanece en el libro como auditoría.
    /// </summary>
    Task<VacationMovementDto> AnularAsync(
        int movementId,
        VacationVoidInput input,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reasigna una solicitud: anula el Goce vigente y crea uno nuevo enlazado por
    /// <c>MovimientoAnteriorID</c>. Todo en una sola transacción y con motivo obligatorio.
    /// </summary>
    Task<VacationMovementDto> ReasignarGoceAsync(
        int vacationId,
        VacationReassignmentInput input,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marca o desmarca una <c>Legales_Vencida</c> como acumulada. Solo cambia el atributo y deja
    /// rastro en la auditoría (quién, cuándo, motivo); no crea bolsa ni traspaso.
    /// </summary>
    Task<VacationMovementDto> MarcarAcumuladaAsync(
        int movementId,
        VacationAccumulatedInput input,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Carga manual de la base histórica de un empleado: un movimiento <c>Ajuste</c> por periodo y
    /// bolsa, con <c>ReferenciaTipo='Apertura'</c> y la fecha de corte en <c>Fecha</c>. La fuente es
    /// la apertura entregada a mano; no usa Excel, ApiBuk ni LedgerFinal.
    /// </summary>
    Task<IReadOnlyList<VacationMovementDto>> RegistrarAperturaAsync(
        VacationOpeningInput input,
        CancellationToken cancellationToken = default);

    /// <summary>Ajuste de días ganados en Legales. Positivo = Devengo; negativo = Ajuste.</summary>
    Task<VacationMovementDto> RegistrarAjusteGanadasAsync(
        VacationGanadasAdjustmentInput input,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Acepta una sugerencia FIFO: crea el Goce y sus <c>Solicitud_Asignaciones</c> en una transacción.
    /// </summary>
    Task<VacationMovementDto> AceptarSugerenciaAsync(
        VacationSuggestionAcceptInput input,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Confirma el borrador completo del empleado: crea un Goce por solicitud con sus
    /// <c>Solicitud_Asignaciones</c> y limpia el borrador. Todo dentro de una sola transacción.
    /// </summary>
    Task<IReadOnlyList<VacationMovementDto>> ConfirmarBorradorAsync(
        int employeeId,
        string actor,
        CancellationToken cancellationToken = default);

    /// <summary>Registra la única contrapartida exacta de un asiento original.</summary>
    Task<VacationMovementDto> RegistrarReversoAsync(
        VacationReversalInput input,
        CancellationToken cancellationToken = default);

    /// <summary>Cierra un período con residual y reclasificación de truncas, de forma idempotente.</summary>
    Task<IReadOnlyList<VacationMovementDto>> RegistrarCierrePeriodoAsync(
        VacationEarningCloseCommand input,
        CancellationToken cancellationToken = default);

    /// <summary>Registra el rescate AC-VN como transferencia de suma cero del período de origen.</summary>
    Task<VacationMovementPairDto> RegistrarConvenioAsync(
        VacationConventionCommand input,
        CancellationToken cancellationToken = default);

    /// <summary>Asigna el exceso adelantado a un período futuro sin duplicar el goce original.</summary>
    Task<IReadOnlyList<VacationRequestAssignmentDto>> AsignarAdelantoAsync(
        VacationAdvanceAssignmentCommand input,
        CancellationToken cancellationToken = default);

    /// <summary>Goce V2 con reparto FIFO explícito por vínculo y período.</summary>
    Task<VacationMovementDto> RegistrarGoceAsignadoAsync(
        VacationAssignedGoceInput input,
        CancellationToken cancellationToken = default,
        bool requireProjection = false);

    /// <summary>Reverso y nueva publicación del goce en una única transacción.</summary>
    Task<VacationMovementDto> ReemplazarGoceAsignadoAsync(
        VacationReplaceGoceInput input,
        CancellationToken cancellationToken = default,
        bool requireProjection = false);
}

/// <summary>Saldo total y su desglose. <c>Total</c> = suma de todas las líneas vigentes.</summary>
public sealed record VacationMovementBalanceDto(
    int EmployeeId,
    decimal Total,
    IReadOnlyList<VacationMovementBalanceLineDto> Lines);

/// <summary>Una bolsa dentro de un periodo. <c>Days</c> ya viene con signo aplicado.</summary>
public sealed record VacationMovementBalanceLineDto(
    string? Period,
    string? Bag,
    decimal Days);

/// <summary>Asiento creado o leído del libro.</summary>
public sealed record VacationMovementDto(
    int MovementId,
    int EmployeeId,
    string Type,
    string? Bag,
    string? Period,
    DateOnly Date,
    decimal Days,
    string? ReferenceType,
    int? ReferenceId,
    string State,
    string? VinculoLaboralId = null,
    string? EarningPeriodId = null,
    string? PostingKey = null,
    int? ReversalOfMovementId = null,
    string? SourceSystem = null);

/// <summary>Par de asientos que se mueven juntos (traspaso o vencimiento).</summary>
public sealed record VacationMovementPairDto(
    VacationMovementDto Origin,
    VacationMovementDto Destination);

public sealed record VacationAccrualInput(
    int EmployeeId,
    decimal Days,
    string Bag,
    string? Period,
    DateOnly Date,
    string? ReferenceType = null,
    int? ReferenceId = null,
    string? Reason = null,
    string? CreatedBy = null,
    string? VinculoLaboralId = null,
    string? EarningPeriodId = null,
    string? PostingKey = null,
    string? SourceSystem = null,
    string? SourceRecordKey = null,
    string? SourceHash = null,
    int? OpeningRunId = null);

public sealed record VacationTruncaInput(
    int EmployeeId,
    decimal Days,
    string Period,
    DateOnly Date,
    string? Reason = null,
    string? CreatedBy = null,
    string? VinculoLaboralId = null,
    string? EarningPeriodId = null,
    string? PostingKey = null,
    string? SourceSystem = null,
    string? SourceRecordKey = null);

public sealed record VacationGoceInput(
    int EmployeeId,
    int VacationId,
    decimal Days,
    DateOnly Date,
    string? Period = null,
    string? Bag = null,
    string? CreatedBy = null,
    string? VinculoLaboralId = null,
    string? EarningPeriodId = null,
    string? PostingKey = null,
    string? SourceSystem = null,
    string? SourceRecordKey = null,
    string? SourceHash = null);

public sealed record VacationTransferInput(
    int EmployeeId,
    string OriginBag,
    string DestinationBag,
    string? OriginPeriod,
    string? DestinationPeriod,
    decimal Days,
    DateOnly Date,
    string ReferenceType,
    int ReferenceId,
    string? Reason = null,
    string? CreatedBy = null,
    string? VinculoLaboralId = null,
    string? EarningPeriodId = null,
    string? PostingKey = null,
    string? SourceSystem = null,
    int? OpeningRunId = null);

public sealed record VacationExpirationInput(
    int EmployeeId,
    string OriginPeriod,
    string DestinationPeriod,
    decimal Days,
    DateOnly Date,
    int ReferenceId,
    string? Reason = null,
    string? CreatedBy = null,
    string? VinculoLaboralId = null,
    string? EarningPeriodId = null,
    string? PostingKey = null,
    string? SourceSystem = null,
    int? OpeningRunId = null);

public sealed record VacationCompensationInput(
    int EmployeeId,
    decimal Days,
    string Bag,
    DateOnly Date,
    string? Period = null,
    int? VacationId = null,
    string? Reason = null,
    string? CreatedBy = null,
    int? AcuerdoCompraId = null,
    string? VinculoLaboralId = null,
    string? EarningPeriodId = null,
    string? PostingKey = null,
    string? SourceSystem = null,
    string? SourceRecordKey = null,
    string? SourceHash = null,
    int? OpeningRunId = null);

public sealed record VacationGanadasAdjustmentInput(
    int EmployeeId,
    string Period,
    decimal Days,
    DateOnly Date,
    string? Reason = null,
    string? CreatedBy = null,
    string? VinculoLaboralId = null,
    string? EarningPeriodId = null,
    string? PostingKey = null,
    string? SourceSystem = null,
    int? OpeningRunId = null);

public sealed record VacationSuggestionAcceptInput(
    int EmployeeId,
    int VacationId,
    DateOnly Date,
    string Actor,
    IReadOnlyList<VacationSuggestionAllocationInput> Allocations);

public sealed record VacationSuggestionAllocationInput(
    string Bag,
    string? Period,
    decimal Days,
    bool EsAcumulada = false);

/// <summary>Datos obligatorios de la anulación lógica.</summary>
public sealed record VacationVoidInput(
    string Motivo,
    string AnuladoPor);

/// <summary>Nuevo reparto de una solicitud reasignada.</summary>
public sealed record VacationReassignmentInput(
    string Motivo,
    string ReasignadoPor,
    DateOnly Date,
    IReadOnlyList<VacationReassignmentAllocationInput> Asignaciones,
    string? PostingKey = null,
    string? SourceSystem = null,
    string? SourceRecordKey = null);

public sealed record VacationReassignmentAllocationInput(
    string Bag,
    string? Period,
    decimal Days);

/// <summary>Acción auditada para marcar/desmarcar una vencida como acumulada.</summary>
public sealed record VacationAccumulatedInput(
    bool EsAcumulada,
    string Motivo,
    string Actor);

/// <summary>
/// Apertura manual de un empleado: todas las líneas comparten la fecha de corte, que queda en
/// <c>Fecha</c> de cada movimiento de apertura.
/// </summary>
public sealed record VacationOpeningInput(
    int EmployeeId,
    DateOnly CutoffDate,
    string Motivo,
    string Actor,
    IReadOnlyList<VacationOpeningLineInput> Lineas,
    int? OpeningRunId = null);

/// <summary>Una bolsa/periodo de la apertura. Días siempre positivos.</summary>
public sealed record VacationOpeningLineInput(
    string Bag,
    string Period,
    decimal Days,
    bool EsAcumulada = false,
    string? PostingKey = null,
    string? VinculoLaboralId = null,
    decimal? DerechosGenerados = null,
    decimal? TruncasGeneradas = null,
    decimal? GoceEfectivo = null,
    decimal? Compensaciones = null);

/// <summary>Reverso exacto y único de un asiento original.</summary>
public sealed record VacationReversalInput(
    int MovementId,
    string Motivo,
    string Actor,
    DateOnly Date,
    string PostingKey);

/// <summary>Cierre idempotente de un período anual con el núcleo T/P/C aprobado.</summary>
public sealed record VacationEarningCloseCommand(
    int EmployeeId,
    string VinculoLaboralId,
    string EarningPeriodId,
    string Period,
    decimal TargetRight,
    decimal RecognizedRights,
    decimal ConsumedDays,
    DateOnly ClosureDate,
    string Actor,
    string RuleVersion = "v1",
    string? FuturePeriod = null,
    string? PostingKeyPrefix = null,
    int ReferenceId = 0);

/// <summary>Rescate AC-VN con validación de disponibilidad del período de origen.</summary>
public sealed record VacationConventionCommand(
    int EmployeeId,
    string VinculoLaboralId,
    string OriginPeriod,
    decimal DocumentedDays,
    decimal AvailableNonConsumedDays,
    DateOnly ExpirationDate,
    DateOnly Date,
    string Actor,
    string PostingKey,
    string? Reason = null,
    int ReferenceId = 0);

/// <summary>Asignación de un exceso adelantado a un período futuro, sin nuevo goce.</summary>
public sealed record VacationAdvanceAssignmentCommand(
    int EmployeeId,
    int MovementId,
    string VinculoLaboralId,
    decimal Days,
    string FuturePeriod,
    DateOnly Date,
    string Actor,
    string? Reason = null);

public sealed record VacationRequestAssignmentDto(
    int AssignmentId,
    int VacationId,
    int MovementId,
    string Bag,
    string? Period,
    decimal Days);

public sealed record VacationAssignedGoceInput(
    int EmployeeId,
    int VacationId,
    DateOnly Date,
    string VinculoLaboralId,
    string EarningPeriodId,
    string PostingKey,
    decimal Days,
    IReadOnlyList<VacationAssignedGoceAllocation> Allocations);

public sealed record VacationAssignedGoceAllocation(
    string Bag,
    string? Period,
    decimal Days);

public sealed record VacationReplaceGoceInput(
    int OriginalMovementId,
    string ReversalPostingKey,
    string Reason,
    string Actor,
    DateOnly Date,
    VacationAssignedGoceInput Replacement);

