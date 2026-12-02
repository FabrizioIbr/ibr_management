using Ibr.Application.Auth;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Auth;

/// <inheritdoc />
public sealed class UserSessionValidator(IDbContextFactory<IbrDbContext> dbContextFactory) : IUserSessionValidator
{
    public async Task<bool> IsValidAsync(int userId, CancellationToken cancellationToken = default)
    {
        // Contexto propio por validación: el revalidate de la cookie nunca debe compartir (ni
        // bloquear) el DbContext del circuito de Blazor Server.
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        // Con Entra ID no hay hash que comparar: la sesión sigue vigente mientras la cuenta exista
        // y esté activa. Desactivarla (o borrarla) corta la cookie en la siguiente petición.
        var activeAccounts = await dbContext.AppUsers
            .AsNoTracking()
            .CountAsync(user => user.UserId == userId && user.IsActive == true, cancellationToken);

        return activeAccounts == 1;
    }
}
