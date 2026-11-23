namespace Ibr.Application.Auth;

/// <summary>Empleado disponible para el buscador del modo Camaleón.</summary>
public sealed record ImpersonationEmployeeDto(int EmployeeId, string FullName, string Email);

/// <summary>Resultado de iniciar una suplantación; incluye el id del registro de auditoría.</summary>
public sealed record ImpersonationStartResult(
    bool Success,
    string? Error,
    int EmployeeId,
    string EmployeeName,
    int LogId,
    bool Forbidden = false,
    DateTime? ExpiresAtUtc = null,
    int Renewals = 0)
{
    public static ImpersonationStartResult Fail(string error, bool forbidden = false) =>
        new(false, error, 0, string.Empty, 0, forbidden);
}

/// <summary>Motivos de cierre de una suplantación (CHECK de Log_Impersonation.CloseReason).</summary>
public static class ImpersonationCloseReasons
{
    public const string Manual = "manual";
    public const string Expired = "expirada";
    public const string Orphan = "huerfana";
}

/// <summary>Estado vigente de una suplantación, calculado desde la fila del log (no desde el claim).</summary>
public sealed record ImpersonationSessionState(bool IsActive, DateTime? ExpiresAtUtc, int Renewals);

/// <summary>Resultado de renovar una suplantación.</summary>
public sealed record ImpersonationRenewResult(
    bool Success,
    string? Error,
    bool Expired,
    DateTime? ExpiresAtUtc,
    int Renewals);

/// <summary>Cuerpo de <c>POST /api/impersonation</c>.</summary>
public sealed record ImpersonationRequest(int EmployeeId);

/// <summary>
/// Suplantación de solo lectura para super administradores: cambia el empleado efectivo de la
/// sesión sin volver a autenticarse y deja rastro en <c>Log_Impersonation</c>.
/// </summary>
public interface IImpersonationService
{
    Task<ImpersonationStartResult> StartAsync(
        int adminUserId,
        int employeeId,
        string? ip = null,
        CancellationToken cancellationToken = default);

    /// <summary>Cierra el registro de auditoría. Idempotente.</summary>
    Task EndAsync(int logId, CancellationToken cancellationToken = default);

    /// <summary>Cierra los logs abiertos del actor (al iniciar sesión o una nueva suplantación).</summary>
    Task CloseOpenSessionsAsync(int adminUserId, CancellationToken cancellationToken = default);

    /// <summary>Valida el log: cierra la fila si ya expiró. No decide sobre el claim.</summary>
    Task<ImpersonationSessionState> ValidateSessionAsync(
        int adminUserId, int logId, int employeeId, CancellationToken cancellationToken = default);

    /// <summary>Renueva la ventana si el log lo permite; el tope absoluto sale de StartedAt.</summary>
    Task<ImpersonationRenewResult> RenewAsync(
        int adminUserId, int logId, int employeeId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ImpersonationEmployeeDto>> SearchAsync(
        string term,
        CancellationToken cancellationToken = default);
}
