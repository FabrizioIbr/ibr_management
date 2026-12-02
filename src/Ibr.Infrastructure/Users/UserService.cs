using System.Data.Common;
using Ibr.Application.Users;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Users;

/// <summary>
/// Directorio de usuarios del modelo de identidad legado (<c>Users</c>). Sigue alimentando
/// <c>GET /api/users</c> mientras la UI de Maestros no migre a <c>Usuarios</c> (AppUser).
/// </summary>
/// <remarks>
/// <c>Positions</c> es un catálogo heredado que puede no existir en esta instalación
/// (<c>MaestrosCatalogRegistry</c> lo declara «no publicado»). Antes de esta corrección la consulta
/// proyectaba <c>user.Position.PositionName</c>, lo que obligaba a un <c>JOIN</c> con esa tabla y
/// hacía fallar el endpoint con «Invalid object name» cuando la tabla no existía.
/// Ahora se comprueba su existencia una vez por llamada y, si no está, se devuelve
/// <c>PositionName = null</c> en lugar de romper. No se recrea la tabla: la corrección es de código,
/// no de esquema (docs/database/13-decisiones-arquitectonicas.md §4).
/// </remarks>
public sealed class UserService(IDbContextFactory<IbrDbContext> dbContextFactory) : IUserService
{
    public async Task<IReadOnlyList<UserDto>> GetActiveAsync(
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var active = dbContext.Users
            .AsNoTracking()
            .Where(user => user.DeletedAt == null && user.IsActive == true);

        if (await LegacyPositionsAvailableAsync(dbContext, cancellationToken))
        {
            return await active
                .OrderBy(user => user.LastName)
                .ThenBy(user => user.FirstName)
                .Select(user => new UserDto(
                    user.UserId,
                    user.FirstName + " " + user.LastName,
                    user.Email,
                    user.Position.PositionName))
                .ToListAsync(cancellationToken);
        }

        return await active
            .OrderBy(user => user.LastName)
            .ThenBy(user => user.FirstName)
            .Select(user => new UserDto(
                user.UserId,
                user.FirstName + " " + user.LastName,
                user.Email,
                null))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Comprueba si el catálogo legado <c>Positions</c> existe en la base. Un fallo de objeto
    /// inexistente se traduce en <c>false</c>; cualquier otro error de datos se propaga.
    /// </summary>
    private static async Task<bool> LegacyPositionsAvailableAsync(
        IbrDbContext dbContext,
        CancellationToken cancellationToken)
    {
        try
        {
            _ = await dbContext.Positions
                .AsNoTracking()
                .Select(position => position.PositionId)
                .FirstOrDefaultAsync(cancellationToken);
            return true;
        }
        catch (DbException)
        {
            return false;
        }
    }
}
