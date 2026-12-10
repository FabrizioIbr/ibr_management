namespace Ibr.Application.Ibri.Contracts;

/// <summary>
/// Contexto de la sesion de Ibri. La identidad la resuelve el servidor con los mecanismos
/// existentes; ningun identificador enviado por la interfaz se usa como evidencia de autorizacion.
/// </summary>
public sealed record IbriContext(
    string Route,
    string? PortalCode,
    string? PortalName,
    int? UserId,
    int? EmployeeId,
    string? DisplayName,
    IReadOnlyList<string> Roles,
    bool IsImpersonating,
    int? SelectedEmployeeId)
{
    public string PortalLabel =>
        string.IsNullOrWhiteSpace(PortalName) ? "iBr Perú" : PortalName;

    public bool IsAuthenticated => UserId is > 0;

    public static IbriContext Empty(string route) =>
        new(route, null, null, null, null, null, [], false, null);
}
