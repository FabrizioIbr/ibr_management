namespace Ibr.Application.Auth;

/// <summary>Áreas funcionales que se protegen por portal. Cada una se identifica por una ruta
/// representativa de sus secciones en la base (Portals/PortalSections), no por el nombre del portal.</summary>
public enum PortalArea
{
    ControlVacaciones = 0,
    Remuneraciones = 1,
    GestionMaestros = 2
}

/// <summary>Nombres de políticas de autorización por portal y por escritura.</summary>
public static class PortalPolicies
{
    /// <summary>Solo sesión (sin portal): política explícita para endpoints fuera de las áreas de 3A.</summary>
    public const string Authenticated = "Authenticated";

    public const string ControlVacaciones = "Portal:ControlVacaciones";
    public const string GestionMaestros = "Portal:GestionMaestros";

    // Lectura y escritura de Remuneraciones son políticas distintas a propósito: 3C podrá negar
    // la escritura durante una suplantación sin tocar la lectura.
    public const string RemuneracionesRead = "Portal:Remuneraciones:Read";
    public const string RemuneracionesWrite = "Portal:Remuneraciones:Write";
    public const string RemuneracionesAdmin = "Portal:Remuneraciones:Admin";

    /// <summary>Rol más alto de la aplicación; hoy exige el borrado de auditoría de Remuneraciones.</summary>
    public const string HighestRole = "System_Admin";
}

/// <summary>
/// Ruta representativa que identifica el área. Si la sección existe en un portal, ese portal
/// concede el área; se usa la ruta real (estable en código) y no el nombre editable del portal.
/// </summary>
public static class PortalAreaRoutes
{
    public static string For(PortalArea area) => area switch
    {
        PortalArea.ControlVacaciones => "/control-vacaciones/dashboard",
        PortalArea.Remuneraciones => "/remuneraciones/vacaciones",
        PortalArea.GestionMaestros => "/admin/secciones",
        _ => throw new ArgumentOutOfRangeException(nameof(area))
    };
}
