using Ibr.Application.Auth;

namespace Ibr.Web.Auth;

/// <summary>
/// Implementación de la sesión HTTP. En 3C/3B este es el ÚNICO punto que cambia para que la
/// autorización use el usuario efectivo en lugar del actor.
/// </summary>
public sealed class CurrentUserAccessor(IHttpContextAccessor httpContextAccessor) : ICurrentUserAccessor
{
    private System.Security.Claims.ClaimsPrincipal? User => httpContextAccessor.HttpContext?.User;

    public int? UserId => User?.GetUserId();

    public int? EmployeeId => User?.GetRealEmployeeId();
}
