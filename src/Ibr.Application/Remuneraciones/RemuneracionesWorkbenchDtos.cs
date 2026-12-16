namespace Ibr.Application.Remuneraciones;

/// <summary>
/// Empleado listo para la mesa de trabajo. El campo <see cref="Discrepancias"/> se conserva por
/// compatibilidad de contrato en 0: la conciliacion vigente se expone mediante
/// <c>IVacationManagementService</c>.
/// </summary>
public sealed record EmpleadoWorkbenchDto(
    int EmployeeId,
    string? NumeroDocumento,
    string NombreCompleto,
    int Discrepancias,
    string? Estado = null)
{
    /// <summary>Texto del buscador y del desplegable de coincidencias.</summary>
    public string Etiqueta => string.IsNullOrWhiteSpace(NumeroDocumento)
        ? NombreCompleto
        : $"{NombreCompleto} - DNI {NumeroDocumento}";

    public bool TieneDiscrepancias => Discrepancias > 0;

    /// <summary>Los selectores de vacaciones ocultan a los cesados; null = instancia sin estado.</summary>
    public bool EsActivo => Estado is null || string.Equals(Estado, "activo", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Una fila del <c>Vacaciones_LedgerFinal</c> (una bolsa de un periodo).</summary>
public sealed record LedgerRowDto(
    int LedgerId,
    int EmployeeId,
    string Periodo,
    string Bolsa,
    DateOnly? InicioPeriodo,
    DateOnly? FinPeriodo,
    DateOnly? MaximoGoce,
    decimal Ganadas,
    decimal Tomadas,
    decimal Compensadas,
    decimal Adelantadas,
    decimal Vencidas,
    decimal Truncas,
    decimal Acumuladas,
    decimal Saldo,
    /// <summary>Hay un convenio local vigente para este empleado y periodo: Acumuladas es de solo lectura.</summary>
    bool TieneConvenioLocal = false,
    /// <summary>Hay una compra local vigente para este empleado y periodo: Compensadas es de solo lectura.</summary>
    bool TieneCompraLocal = false);

/// <summary>
/// Fila del Ledger final con los datos del colaborador. Es la fuente del listado global de
/// Saldos por empleado: se lee directamente de <c>Vacaciones_LedgerFinal</c> sin pasar por
/// la seleccion de un colaborador.
/// </summary>
public sealed record LedgerEmpleadoRowDto(
    int LedgerId,
    int EmployeeId,
    string? NumeroDocumento,
    string NombreCompleto,
    string Periodo,
    string Bolsa,
    DateOnly? InicioPeriodo,
    DateOnly? FinPeriodo,
    DateOnly? MaximoGoce,
    decimal Ganadas,
    decimal Tomadas,
    decimal Compensadas,
    decimal Adelantadas,
    decimal Vencidas,
    decimal Truncas,
    decimal Acumuladas,
    decimal Saldo);

/// <summary>Solicitud de vacaciones del colaborador, para el panel derecho de la pestana 1.</summary>
public sealed record SolicitudWorkbenchDto(
    int VacationId,
    DateOnly StartDate,
    DateOnly EndDate,
    string Status,
    decimal WorkingDays,
    decimal CalendarDays,
    DateTime? RequestedAt);

/// <summary>Periodo disponible en el filtro superior del ledger.</summary>
public sealed record PeriodoWorkbenchDto(string Periodo);

/// <summary>Todo lo que necesita el panel de control para un empleado y periodo.</summary>
public sealed record EmpleadoWorkbenchDetalleDto(
    EmpleadoWorkbenchDto Empleado,
    string? Periodo,
    IReadOnlyList<LedgerRowDto> Ledger,
    IReadOnlyList<SolicitudWorkbenchDto> Solicitudes);

/// <summary>Datos que llegan al endpoint de edicion en linea de una celda del ledger.</summary>
public sealed record LedgerCellUpdateRequest(string Campo, decimal Valor);

/// <summary>Resultado de una edicion en linea, con el valor anterior para la bitacora y la UI.</summary>
public sealed record LedgerCellUpdateResultDto(
    int LedgerId,
    string Campo,
    decimal ValorAnterior,
    decimal ValorNuevo,
    DateTime ActualizadoEl);

/// <summary>Nombres de los campos editables del ledger, tal como viajan al endpoint.</summary>
public static class LedgerCampos
{
    public const string Ganadas = nameof(LedgerRowDto.Ganadas);
    public const string Tomadas = nameof(LedgerRowDto.Tomadas);
    public const string Compensadas = nameof(LedgerRowDto.Compensadas);
    public const string Adelantadas = nameof(LedgerRowDto.Adelantadas);
    public const string Vencidas = nameof(LedgerRowDto.Vencidas);
    public const string Truncas = nameof(LedgerRowDto.Truncas);
    public const string Acumuladas = nameof(LedgerRowDto.Acumuladas);
    public const string Saldo = nameof(LedgerRowDto.Saldo);

    public static readonly IReadOnlyList<string> Editables =
        [Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas, Saldo];
}

/// <summary>
/// Tipo reservado para la bitacora persistente de ediciones manuales del ledger. Mientras no exista
/// su tabla, el endpoint de edicion deja el evento en el log estructurado del servidor.
/// </summary>
public static class BitacoraLedger
{
    public const string EdicionManual = "EDICION_MANUAL_LEDGER";
}
