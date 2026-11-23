using Ibr.Application.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Ibr.Web.Auth;

/// <summary>Exige que el usuario EFECTIVO tenga alguno de los roles indicados (no los del actor).</summary>
public sealed record EffectiveRoleRequirement(IReadOnlyList<string> AnyOf) : IAuthorizationRequirement;

/// <summary>Exige la capacidad de suplantar del ACTOR (claim de la sesión).</summary>
public sealed record ActorCanImpersonateRequirement : IAuthorizationRequirement;

public sealed class EffectiveRoleHandler(ICurrentUserAccessor accessor)
    : AuthorizationHandler<EffectiveRoleRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        EffectiveRoleRequirement requirement)
    {
        var effective = await accessor.ResolveAsync(context.User);
        if (effective.UserId is null) return;

        if (requirement.AnyOf.Any(role => effective.Roles.Contains(role, StringComparer.OrdinalIgnoreCase)))
        {
            context.Succeed(requirement);
        }
    }
}

public sealed class ActorCanImpersonateHandler : AuthorizationHandler<ActorCanImpersonateRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        ActorCanImpersonateRequirement requirement)
    {
        if (context.User.CanImpersonate())
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
