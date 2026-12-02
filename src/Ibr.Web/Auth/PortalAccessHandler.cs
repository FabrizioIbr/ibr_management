using Ibr.Application.Auth;
using Ibr.Application.Portals;
using Microsoft.AspNetCore.Authorization;

namespace Ibr.Web.Auth;

/// <summary>Exige acceso al portal que contiene el área indicada.</summary>
public sealed record PortalAccessRequirement(PortalArea Area) : IAuthorizationRequirement;

/// <summary>
/// Único handler de acceso por portal. Deniega por defecto: sin usuario, sin cuenta activa o sin
/// portal accesible no hay <c>Succeed</c>. El usuario se toma de <see cref="ICurrentUserAccessor"/>,
/// que en 3B pasará a resolver el usuario efectivo.
/// </summary>
public sealed class PortalAccessHandler(
    ICurrentUserAccessor currentUser,
    IPortalAccessService accessService) : AuthorizationHandler<PortalAccessRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PortalAccessRequirement requirement)
    {
        var effective = await currentUser.ResolveAsync(context.User);
        if (effective.UserId is null)
        {
            return;
        }

        if (await accessService.CanAccessAsync(effective.UserId.Value, requirement.Area))
        {
            context.Succeed(requirement);
        }
    }
}
