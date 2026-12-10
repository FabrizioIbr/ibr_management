using Ibr.Application.Auth;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;

namespace Ibr.Web.Auth;

/// <summary>
/// Guard de escritura para Blazor y para los servicios resueltos en una petición HTTP. Bajo
/// suplantación siempre deniega (solo lectura absoluta) y consulta el log directamente para no
/// depender únicamente del claim de la cookie: durante la ventana de contexto obsoleto, los claims
/// siguen presentes y la escritura debe seguir denegada.
/// </summary>
public sealed class ImpersonationWriteGuard(
    AuthenticationStateProvider authenticationState,
    IHttpContextAccessor httpContextAccessor,
    IImpersonationService impersonation,
    IHostEnvironment? environment = null,
    IConfiguration? configuration = null) : IImpersonationWriteGuard
{
    public async Task<bool> CanWriteAsync(CancellationToken cancellationToken = default)
    {
        var user = await ResolveUserAsync();

        if (!user.IsImpersonating())
        {
            return true;
        }

        var actorId = user.GetUserId();
        var logId = user.GetImpersonationLogId();
        var employeeId = user.GetImpersonatedEmployeeId();

        if (actorId is not null && logId is not null && employeeId is not null)
        {
            // La decisión no depende del claim: se confirma contra la fila del log.
            var session = await impersonation.ValidateSessionAsync(
                actorId.Value, logId.Value, employeeId.Value, cancellationToken);
            if (environment?.IsDevelopment() == true
                && configuration?.GetValue<bool>("Auth:AllowImpersonationWritesForDevelopment") == true
                && session.IsActive)
            {
                return true;
            }
        }

        // Con claims de suplantación presentes la escritura se deniega aunque el log ya haya
        // expirado: el acceso de escritura vuelve solo cuando la cookie se reemite sin ellos.
        return false;
    }

    public async Task EnsureCanWriteAsync(CancellationToken cancellationToken = default)
    {
        if (!await CanWriteAsync(cancellationToken))
        {
            throw new ImpersonationWriteDeniedException();
        }
    }

    private async Task<System.Security.Claims.ClaimsPrincipal> ResolveUserAsync()
    {
        var httpUser = httpContextAccessor.HttpContext?.User;
        if (httpUser?.Identity?.IsAuthenticated == true)
        {
            return httpUser;
        }

        try
        {
            return (await authenticationState.GetAuthenticationStateAsync()).User;
        }
        catch (InvalidOperationException)
        {
            // Fuera de un circuito Blazor (jobs, pruebas) no hay suplantación posible.
            return new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity());
        }
    }
}
