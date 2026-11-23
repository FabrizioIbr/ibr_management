using Ibr.Application.Auth;

namespace Ibr.Application.Portals;

/// <summary>
/// Acceso por área funcional. Deniega por defecto: cuenta inexistente o inactiva, o sin un portal
/// accesible que contenga la sección representativa del área, no concede nada.
/// </summary>
public interface IPortalAccessService
{
    Task<bool> CanAccessAsync(int userId, PortalArea area, CancellationToken cancellationToken = default);
}
