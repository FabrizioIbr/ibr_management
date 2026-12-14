using Ibr.Application.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;

namespace Ibr.Web.Auth;

public sealed class RemuneracionesHistoricalWriteGuard(
    AuthenticationStateProvider authenticationState,
    IAuthorizationService authorization) : IRemuneracionesHistoricalWriteGuard
{
    public async Task EnsureCanWriteAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = (await authenticationState.GetAuthenticationStateAsync()).User;
        var result = await authorization.AuthorizeAsync(user, null, PortalPolicies.RemuneracionesHistoricalWrite);
        if (!result.Succeeded)
            throw new UnauthorizedAccessException("Se requiere rol efectivo RRHH o System_Admin y acceso a Remuneraciones para regularizar el histórico.");
    }
}
