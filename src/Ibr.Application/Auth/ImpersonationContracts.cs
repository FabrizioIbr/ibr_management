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
    bool Forbidden = false)
{
    public static ImpersonationStartResult Fail(string error, bool forbidden = false) =>
        new(false, error, 0, string.Empty, 0, forbidden);
}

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

    Task<IReadOnlyList<ImpersonationEmployeeDto>> SearchAsync(
        string term,
        CancellationToken cancellationToken = default);
}
