using Ibr.Application.Auth;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Auth;

/// <summary>
/// Une la identidad de Microsoft Entra ID con la cuenta local de <c>Usuarios</c>. No verifica
/// contraseñas: el token de Entra ID es la única credencial.
/// </summary>
public sealed class AuthService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IImpersonationService impersonation,
    TimeProvider clock,
    ILogger<AuthService> logger) : IAuthService
{
    /// <summary>Valor de <c>Usuarios.ExternalProvider</c> para las cuentas de Microsoft.</summary>
    public const string EntraProvider = "EntraId";

    public async Task<AuthenticatedUserDto?> ResolveEntraUserAsync(
        string tenantId,
        string objectId,
        string email,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var normalizedEmail = email?.Trim() ?? string.Empty;

        if (normalizedEmail.Length == 0
            || string.IsNullOrWhiteSpace(tenantId)
            || string.IsNullOrWhiteSpace(objectId))
        {
            return null;
        }

        var subject = $"{tenantId.Trim()}:{objectId.Trim()}";

        // Take(2): si dos cuentas comparten el correo, la ambigüedad se rechaza en vez de adivinar.
        var candidates = await dbContext.AppUsers
            .Include(candidate => candidate.Employee)
            .Include(candidate => candidate.Roles)
            .Where(candidate => candidate.IsActive == true
                && candidate.EmailCorporativo == normalizedEmail)
            .Take(2)
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
        {
            logger.LogWarning(
                "Login de Microsoft rechazado: el correo {Correo} no está registrado en Usuarios.",
                Mask(normalizedEmail));
            return null;
        }

        if (candidates.Count > 1)
        {
            logger.LogWarning(
                "Login de Microsoft rechazado: el correo {Correo} coincide con más de una cuenta.",
                Mask(normalizedEmail));
            return null;
        }

        var appUser = candidates[0];

        // El vínculo es inmutable: si la cuenta ya apunta a otro sujeto, no se reescribe.
        if (!string.IsNullOrWhiteSpace(appUser.ExternalSubject)
            && !string.Equals(appUser.ExternalSubject, subject, StringComparison.Ordinal))
        {
            logger.LogWarning(
                "Login de Microsoft rechazado: la cuenta {UsuarioId} ya está vinculada a otra identidad.",
                appUser.UserId);
            return null;
        }

        var changed = false;

        if (string.IsNullOrWhiteSpace(appUser.ExternalSubject))
        {
            appUser.ExternalProvider = EntraProvider;
            appUser.ExternalSubject = subject;
            changed = true;
        }

        // Desde esta versión la contraseña local ya no existe: toda cuenta que entra es de Entra ID.
        if (!string.Equals(appUser.AuthenticationSource, AppUserAuthentication.EntraId, StringComparison.Ordinal))
        {
            appUser.AuthenticationSource = AppUserAuthentication.EntraId;
            changed = true;
        }

        if (changed)
        {
            appUser.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        // Un login nuevo no debe dejar suplantaciones abiertas de una sesión anterior.
        await impersonation.CloseOpenSessionsAsync(appUser.UserId, cancellationToken);

        return new AuthenticatedUserDto(
            appUser.UserId,
            appUser.EmailCorporativo ?? string.Empty,
            appUser.Employee?.FullName ?? appUser.EmailCorporativo ?? string.Empty)
        {
            Roles = appUser.Roles.Select(role => role.RoleName).ToArray(),
            EmployeeId = appUser.EmployeeId,
            Store = AuthUserStore.App,
            CanImpersonate = appUser.CanImpersonate
        };
    }

    /// <summary>Deja la cuenta legible para el operador sin el buzón completo en el log.</summary>
    private static string Mask(string email)
    {
        var at = email.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0)
        {
            return "***";
        }

        var local = email[..at];
        var visible = Math.Min(2, local.Length);
        return $"{local[..visible]}***{email[at..]}";
    }
}
