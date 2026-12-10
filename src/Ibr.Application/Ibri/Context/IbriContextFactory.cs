using Ibr.Application.Auth;
using Ibr.Application.Ibri.Contracts;
using Ibr.Application.Portals;

namespace Ibr.Application.Ibri.Context;

/// <summary>Construye el contexto de Ibri a partir de datos ya autorizados por el servidor.</summary>
public static class IbriContextFactory
{
    public static IbriContext Create(
        string route,
        PortalDto? portal,
        EffectiveUserContext user,
        int? selectedEmployeeId = null) =>
        new(
            NormalizeRoute(route),
            portal?.Code,
            portal?.Name,
            user.UserId,
            user.EmployeeId,
            user.FullName,
            user.Roles,
            user.IsImpersonating,
            selectedEmployeeId);

    public static string NormalizeRoute(string route)
    {
        if (string.IsNullOrWhiteSpace(route)) return "/";

        var end = route.IndexOfAny(['?', '#']);
        if (end >= 0) route = route[..end];

        return "/" + route.Trim().Trim('/');
    }
}
