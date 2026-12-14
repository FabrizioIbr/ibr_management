using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations.Communication;

/// <summary>Configuración del correo de planificación. Los dominios son una política corporativa.</summary>
public sealed class PlanificacionEnvioOptions
{
    public const string SectionName = "PlanificacionEnvio";

    public IReadOnlyList<string> DominiosAutorizados { get; set; } = ["ibr.com.pe"];
    public int MaxCC { get; set; } = 10;
    public string NombreEmpresa { get; set; } = "iBr Latam";
    public string ColorCorporativo { get; set; } = "#1D4ED8";
}

public static class PlanificacionEnvioEstado
{
    public const string SinComunicar = "Sin comunicar";
    public const string Comunicado = "Comunicado anteriormente";
    public const string Modificado = "Modificado después del envío";
    public const string Error = "Error de envío";
    public const string RequiereConciliacion = "Requiere conciliación";
}

public sealed record PlanificacionSyncStatusDto(
    bool IsRunning,
    DateTime? LastSuccessAtUtc,
    DateTime? LastFailureAtUtc,
    DateTime? LastAttemptAtUtc,
    string? LastFailure,
    string? CronExpression,
    string TimeZoneId)
{
    public bool HasNeverSynced => LastSuccessAtUtc is null && LastAttemptAtUtc is null;
}

public sealed record PlanificacionEnvioSummaryDto(
    int PlanesPendientes,
    int PlanesSinComunicar,
    decimal DiasPendientes)
{
    public int PlanesComunicados => Math.Max(0, PlanesPendientes - PlanesSinComunicar);
}

public sealed record PlanificacionEnvioPeriodoDto(string Periodo, decimal Dias);

public sealed record PlanificacionEnvioItemDto(
    int PlanId,
    string? ConnectId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days,
    string Periodo,
    string TipoVacaciones,
    string EstadoComunicacion,
    bool CanSelect,
    string? BlockReason,
    bool RequiresConciliation,
    string? ConciliationMessage,
    DateTime? LastSentAtUtc,
    DateTime? UpdatedAt,
    bool IsSplitPart,
    IReadOnlyList<PlanificacionEnvioPeriodoDto>? Periodos = null)
{
    public bool IsModifiedAfterSend => EstadoComunicacion == PlanificacionEnvioEstado.Modificado;
    public bool IsError => EstadoComunicacion == PlanificacionEnvioEstado.Error;
}

public sealed record PlanificacionEnvioPageDto(
    int EmployeeId,
    string EmployeeName,
    string? EmployeeEmail,
    bool EmailAutorizado,
    string? EmailWarning,
    IReadOnlyList<PlanificacionEnvioItemDto> Planes,
    PlanificacionEnvioSummaryDto Resumen,
    PlanificacionSyncStatusDto Sync,
    IReadOnlyList<string> DominiosAutorizados);

public sealed record PlanificacionEnvioSnapshotDto(
    int PlanId,
    string? ConnectId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days,
    string Periodo,
    string TipoVacaciones,
    DateTime? UpdatedAt,
    string? SolicitudId,
    string? EstadoPlan,
    IReadOnlyList<PlanificacionEnvioPeriodoDto>? Periodos = null,
    IReadOnlyList<PlanificacionEnvioFraccionamientoDto>? AtribucionesFraccionamiento = null)
{
    public string FechaTexto => $"{StartDate:dd/MM/yyyy} al {EndDate:dd/MM/yyyy}";
    public string DiasTexto => Days.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
}

public sealed record PlanificacionEnvioFraccionamientoDto(
    string VinculoLaboralId,
    string EarningPeriodId,
    string Bloque,
    decimal Dias,
    string Atribucion,
    string? EvidenciaJson);

public sealed record PlanificacionEnvioPreviewDto(
    string ClaveIdempotencia,
    string HuellaPlanes,
    string TipoEnvio,
    string Asunto,
    string CuerpoHtml,
    string NombreAdjunto,
    byte[] AdjuntoExcel,
    int PlanesCount,
    decimal TotalDias,
    string? DestinatarioSugerido,
    bool EmailAutorizado,
    string? Bloqueo,
    IReadOnlyList<string> DominiosAutorizados,
    IReadOnlyList<PlanificacionEnvioSnapshotDto> Planes)
{
    public bool PuedeEnviar => Bloqueo is null && PlanesCount > 0;
    public long AdjuntoBytes => AdjuntoExcel.LongLength;
}

public sealed record PlanificacionEnvioSendRequest(
    int BossEmployeeId,
    int EmployeeId,
    bool Unrestricted,
    IReadOnlyList<int> PlanIds,
    string ClaveIdempotencia,
    string HuellaPlanes,
    string Destinatario,
    IReadOnlyList<string>? Cc = null);

public sealed record PlanificacionEnvioSendResult(
    bool Succeeded,
    bool RequiereNuevaVistaPrevia,
    string? Error,
    int? EnvioId,
    string? Estado,
    PlanificacionEnvioPreviewDto? PreviewActualizada = null);

/// <summary>Clasificaciones de conciliación; no sustituyen el estado oficial de Buk.</summary>
public static class PlanificacionConciliacionClasificacion
{
    public const string Coincide = "Coincide";
    public const string Descuadre = "Descuadre";
    public const string PorSolicitar = "Por solicitar";
    public const string SolicitudSinPlanificacion = "Solicitud sin planificación";
    public const string AsociacionAmbigua = "Asociación ambigua";
    public const string Resuelto = "Resuelto";
    public const string HistoricaRegularizada = "Histórica regularizada";
}

public static class PlanificacionConciliacionDecision
{
    public const string Adaptar = PlanificacionConciliacionAccion.Adaptar;
    public const string Mantener = PlanificacionConciliacionAccion.Mantener;
    public const string Emparejar = PlanificacionConciliacionAccion.Emparejar;
    public const string Incorporar = PlanificacionConciliacionAccion.IncorporarSolicitud;
}

public sealed record PlanificacionConciliacionItemDto(
    string Key,
    string Clasificacion,
    int? PlanId,
    string? ConnectId,
    DateOnly? PlanStart,
    DateOnly? PlanEnd,
    decimal PlanDays,
    int? VacationId,
    DateOnly? RequestStart,
    DateOnly? RequestEnd,
    decimal RequestDays,
    string? BukStatus,
    decimal DaysDifference,
    bool RequiresReview,
    string Titulo,
    string? Detalle,
    bool CanAdapt,
    bool CanKeep,
    bool CanMatch,
    bool CanIncorporate,
    DateTime? LastDecisionAtUtc,
    string? LastDecision,
    bool IsSplitPart = false,
    int SplitPartCount = 1);

public sealed record PlanificacionConciliacionPageDto(
    int EmployeeId,
    string EmployeeName,
    IReadOnlyList<PlanificacionConciliacionItemDto> Items,
    IReadOnlyDictionary<string, int> Counts,
    int RequiresReviewCount,
    PlanificacionSyncStatusDto Sync);

public sealed record PlanificacionConciliacionResolveRequest(
    int BossEmployeeId,
    int EmployeeId,
    bool Unrestricted,
    string Decision,
    int? PlanId,
    int? VacationId,
    string? Justificacion = null,
    IReadOnlyList<VacationPlanningAllocationLeg>? Allocation = null);

public sealed record PlanificacionConciliacionResolveResult(
    bool Succeeded,
    string? Error,
    string? Detalle);

/// <summary>
/// Regularización histórica controlada: incorpora a la planificación formal solo los planes
/// espejo indicados, validando antes de escribir. Es idempotente y audita cada plan.
/// </summary>
public sealed record RegularizacionHistoricaPlanesRequest(
    IReadOnlyList<int> PlanIds,
    DateOnly Desde,
    DateOnly Hasta,
    string Justificacion,
    int ActorEmployeeId = 0);

public sealed record RegularizacionHistoricaPlanesResult(
    bool Succeeded,
    string? Error,
    int Solicitados,
    int Regularizados,
    int Omitidos,
    IReadOnlyList<int> EmpleadosAfectados);

public interface IPlanificacionEnvioService
{
    Task<PlanificacionEnvioPageDto?> GetAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default);

    Task<PlanificacionEnvioPreviewDto> PrepareAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        IReadOnlyList<int> planIds,
        CancellationToken cancellationToken = default);

    Task<PlanificacionEnvioSendResult> SendAsync(
        PlanificacionEnvioSendRequest request,
        CancellationToken cancellationToken = default);
}

public interface IVacationConciliationService
{
    Task<PlanificacionConciliacionPageDto?> GetAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default);

    Task<PlanificacionConciliacionResolveResult> ResolveAsync(
        PlanificacionConciliacionResolveRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Operación administrativa de una sola pasada: valida y regulariza planes espejo de Buk
    /// como <see cref="Ibr.Domain.Entities.VacationPlanOrigin.BukIncorporado"/>.
    /// </summary>
    Task<RegularizacionHistoricaPlanesResult> RegularizarHistoricosAsync(
        RegularizacionHistoricaPlanesRequest request,
        CancellationToken cancellationToken = default);
}
