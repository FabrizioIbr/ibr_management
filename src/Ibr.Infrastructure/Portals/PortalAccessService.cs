using Ibr.Application.Auth;
using Ibr.Application.Portals;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Portals;

/// <inheritdoc />
public sealed class PortalAccessService(
    IPortalService portals,
    IDbContextFactory<IbrDbContext> dbContextFactory) : IPortalAccessService
{
    public async Task<bool> CanAccessAsync(
        int userId,
        PortalArea area,
        CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
        {
            return false;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var isActive = await db.AppUsers
            .AsNoTracking()
            .AnyAsync(user => user.UserId == userId && user.IsActive == true, cancellationToken);

        // Cuenta inexistente o inactiva: se deniega siempre.
        if (!isActive)
        {
            return false;
        }

        var route = PortalStatus.NormalizePath(PortalAreaRoutes.For(area));
        var accessible = await portals.GetPortalsAsync(userId, cancellationToken);

        return accessible.Any(portal =>
            portal.HasAccess
            && portal.Sections.Any(section =>
                string.Equals(
                    PortalStatus.NormalizePath(section.Route),
                    route,
                    StringComparison.OrdinalIgnoreCase)));
    }
}
