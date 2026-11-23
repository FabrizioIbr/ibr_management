using Ibr.Application.Auth;
using Microsoft.AspNetCore.Components.Authorization;

namespace Ibr.Web.Auth;

/// <summary>
/// Guard de escritura para Blazor: lee el principal del circuito. La suplantación es siempre de
/// solo lectura, así que no consulta la BD ni admite excepciones.
/// </summary>
public sealed class ImpersonationWriteGuard(AuthenticationStateProvider authenticationState)
    : IImpersonationWriteGuard
{
    public async Task<bool> CanWriteAsync(CancellationToken cancellationToken = default)
    {
        var state = await authenticationState.GetAuthenticationStateAsync();
        return !state.User.IsImpersonating();
    }

    public async Task EnsureCanWriteAsync(CancellationToken cancellationToken = default)
    {
        if (!await CanWriteAsync(cancellationToken))
        {
            throw new ImpersonationWriteDeniedException();
        }
    }
}
