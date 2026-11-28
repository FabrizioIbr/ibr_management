namespace Ibr.Application.Remuneraciones;

/// <summary>
/// Empleado listo para la mesa de trabajo. <see cref="Discrepancias"/> cuenta las filas de
/// <c>Vacaciones_Conciliacion</c> del colaborador y alimenta el badge de alerta del panel.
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
        : $"{NombreCompleto} · DNI {NumeroDocumento}";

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
/// «Saldos por empleado»: se lee directamente de <c>Vacaciones_LedgerFinal</c> sin pasar por
/// la selección de un colaborador.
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

/// <summary>Solicitud de vacaciones del colaborador, para el panel derecho de la pestaña 1.</summary>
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

/// <summary>Una línea de <c>Vacaciones_Conciliacion</c> expuesta al "Fixer".</summary>
public sealed record ConciliacionFilaDto(
    int Id,
    string? Periodo,
    string Concepto,
    /// <summary>Valor esperado del Historial Corregido (C4). Se persiste en <c>DiasC1</c>.</summary>
    decimal? ValorC4,
    decimal? ValorApi,
    decimal? ValorLocal,
    decimal Delta,
    string Estado,
    string? Detalle)
{
    public bool TieneDiferencia => Delta != decimal.Zero;
}

/// <summary>Resultado de uno de los 5 filtros de la conciliación detallada.</summary>
public sealed record FiltroConciliacionDto(
    string Key,
    string Label,
    string Descripcion,
    IReadOnlyList<ConciliacionFilaDto> Filas)
{
    public int Total => Filas.Count;

    public bool Cuadra => Total == 0;

    public string Estado => Cuadra
        ? "Sin diferencias"
        : $"{Total} diferencia{(Total == 1 ? string.Empty : "s")}";
}

/// <summary>Estado completo de los 5 filtros para un empleado.</summary>
public sealed record ConciliacionEmpleadoDto(
    EmpleadoWorkbenchDto Empleado,
    IReadOnlyList<FiltroConciliacionDto> Filtros)
{
    public int Total => Filtros.Sum(filtro => filtro.Total);

    /// <summary>El botón "Eliminar auditoría" solo se habilita cuando los 5 filtros están en 0.</summary>
    public bool PuedeEliminarAuditoria => Total == 0;
}

/// <summary>Fila de conciliación con el nombre del empleado, para las pestañas de Compras/Acumulaciones.</summary>
public sealed record ConciliacionFiltroRowDto(
    int Id,
    int EmployeeId,
    string NombreCompleto,
    string? Periodo,
    string Concepto,
    decimal? ValorC4,
    decimal? ValorApi,
    decimal? ValorLocal,
    decimal Delta,
    string Estado,
    string? Detalle);

/// <summary>Discrepancias globales de un filtro (pestaña Convenios y Compras).</summary>
public sealed record ConciliacionFiltroGlobalDto(
    string Concepto,
    int Total,
    IReadOnlyList<ConciliacionFiltroRowDto> Filas);

/// <summary>Fila de la auditoría global (solo lectura) con el detalle ya traducido.</summary>
public sealed record AuditoriaGlobalRowDto(
    int Id,
    int EmployeeId,
    string? NumeroDocumento,
    string NombreCompleto,
    string Concepto,
    string Filtro,
    string? Periodo,
    decimal? ValorC4,
    decimal? ValorApi,
    decimal? ValorLocal,
    decimal Delta,
    string Detalle,
    DateTime Fecha);

/// <summary>Datos que llegan al endpoint de edición en línea de una celda del ledger.</summary>
public sealed record LedgerCellUpdateRequest(string Campo, decimal Valor);

/// <summary>Resultado de una edición en línea, con el valor anterior para la bitácora y la UI.</summary>
public sealed record LedgerCellUpdateResultDto(
    int LedgerId,
    string Campo,
    decimal ValorAnterior,
    decimal ValorNuevo,
    DateTime ActualizadoEl);

/// <summary>Resultado de sincronizar y auditar un solo colaborador contra Buk.</summary>
public sealed record SyncEmpleadoResultDto(
    bool Success,
    string Message,
    int DiscrepanciasRestantes);

/// <summary>Resultado de borrar la auditoría de un colaborador.</summary>
public sealed record DeleteAuditoriaResultDto(
    int EmployeeId,
    int Eliminados,
    string Mensaje);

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

/// <summary>Conceptos que evalúa la auditoría de 5 filtros.</summary>
public static class FiltrosConciliacion
{
    public const string Legales = "Legales";
    public const string Vencidas = "Vencidas";
    public const string Solicitudes = "Solicitudes";
    public const string Compras = "Compras";
    public const string Acumulaciones = "Acumulaciones";

    public static readonly IReadOnlyList<string> Todos =
        [Legales, Vencidas, Solicitudes, Compras, Acumulaciones];
}

/// <summary>
/// Tipo reservado para la bitácora persistente de ediciones manuales del ledger. Mientras no exista
/// su tabla, el endpoint de edición deja el evento en el log estructurado del servidor.
/// </summary>
public static class BitacoraLedger
{
    public const string EdicionManual = "EDICION_MANUAL_LEDGER";
}
