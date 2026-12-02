using Ibr.Application.Auth;
using Ibr.Application.Portals;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace Ibr.Infrastructure.Auth;

/// <summary>
/// Resuelve el usuario efectivo a partir del principal. Bajo suplantación usa el empleado
/// suplantado; si no hay, el real. La cuenta se resuelve por <see cref="IAppUserDirectory"/> y se
/// memoriza con TTL corto (o invalidación por versión de la caché de portales), de modo que
/// desactivar la cuenta efectiva deniegue en el siguiente ciclo.
/// </summary>
public sealed class CurrentUserAccessor(
    IAppUserDirectory directory,
    IPortalService portals,
    IImpersonationService impersonation,
    IMemoryCache cache,
    IOptions<SecurityOptions> options) : ICurrentUserAccessor
{
    public async Task<EffectiveUserContext> ResolveAsync(
        ClaimsPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        var impersonating = principal.GetImpersonatedEmployeeId();
        var employeeId = impersonating ?? principal.GetRealEmployeeId();
        var isImpersonating = impersonating is not null;

        if (isImpersonating && !await IsImpersonationActiveAsync(principal, impersonating!.Value, cancellationToken))
        {
            employeeId = principal.GetRealEmployeeId();
            isImpersonating = false;
        }

        if (employeeId is null)
        {
            return EffectiveUserContext.Empty(isImpersonating);
        }

        var key = $"effective-user:{portals.CacheVersion}:{employeeId.Value}";
        if (cache.TryGetValue(key, out EffectiveUserContext? cached) && cached is not null)
        {
            return cached with { IsImpersonating = isImpersonating };
        }

        var resolved = await directory.ResolveByEmployeeAsync(employeeId.Value, includeInactive: false, cancellationToken);
        if (resolved is null)
        {
            return EffectiveUserContext.Empty(isImpersonating);
        }

        var context = new EffectiveUserContext(
            resolved.UserId,
            resolved.EmployeeId,
            resolved.FullName,
            resolved.Roles,
            resolved.Resolution,
            isImpersonating);

        cache.Set(key, context, TimeSpan.FromSeconds(Math.Max(1, options.Value.EffectiveContextSeconds)));
        return context;
    }

    /// <summary>
    /// Valida el log de suplantación como máximo una vez por <see cref="SecurityOptions.EffectiveContextSeconds"/>.
    /// Así un circuito Blazor abierto deja de usar al sujeto aunque su principal siga con los claims.
    /// </summary>
    private async Task<bool> IsImpersonationActiveAsync(
        ClaimsPrincipal principal,
        int employeeId,
        CancellationToken cancellationToken)
    {
        var actorId = principal.GetUserId();
        var logId = principal.GetImpersonationLogId();

        if (actorId is null || logId is null)
        {
            return false;
        }

        var key = $"impersonation-session:{logId.Value}";
        if (cache.TryGetValue(key, out bool active))
        {
            return active;
        }

        var state = await impersonation.ValidateSessionAsync(
            actorId.Value, logId.Value, employeeId, cancellationToken);
        var ttl = TimeSpan.FromSeconds(Math.Max(1, options.Value.EffectiveContextSeconds));
        cache.Set(key, state.IsActive, ttl);

        return state.IsActive;
    }
}
