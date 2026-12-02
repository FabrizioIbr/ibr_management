using System.Security.Claims;

namespace Ibr.Application.Auth;

/// <summary>
/// Usuario con el que se VE y OPERA el sistema. Bajo suplantación es el usuario efectivo (el
/// colaborador); la gestión de la suplantación y la auditoría siguen usando al actor por separado.
/// </summary>
public sealed record EffectiveUserContext(
    int? UserId,
    int? EmployeeId,
    string? FullName,
    IReadOnlyList<string> Roles,
    AppUserResolution? Resolution,
    bool IsImpersonating)
{
    public static EffectiveUserContext Empty(bool isImpersonating = false) =>
        new(null, null, null, [], null, isImpersonating);
}

/// <summary>
/// Resuelve el usuario efectivo a partir del principal (cookie en HTTP, AuthenticationState en
/// Blazor). Es el ÚNICO punto que cambia entre actor y efectivo.
/// </summary>
public interface ICurrentUserAccessor
{
    Task<EffectiveUserContext> ResolveAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default);
}
