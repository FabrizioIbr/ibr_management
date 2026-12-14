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
    public const string RemuneracionesHistoricalWrite = "Portal:Remuneraciones:HistoricalWrite";
    public const string RemuneracionesAdmin = "Portal:Remuneraciones:Admin";

    /// <summary>Roles administrativos evaluados sobre el usuario EFECTIVO (MasterData, Configuración).</summary>
    public const string EffectiveStaff = "Effective:Staff";

    /// <summary>Integraciones: portal Gestión Maestros + rol efectivo System_Admin.</summary>
    public const string IntegrationsAdmin = "Portal:Integrations:Admin";

    /// <summary>Solo ACTOR: gestionar la suplantación (start/stop/renovar).</summary>
    public const string ActorCanImpersonate = "Actor:CanImpersonate";

    /// <summary>Rol más alto de la aplicación; hoy exige el borrado de auditoría de Remuneraciones.</summary>
    public const string HighestRole = "System_Admin";
}

/// <summary>
/// Código estable de <c>Portals.Code</c> que identifica el área. No depende de la ruta de las
/// secciones (editable en Gestión Maestros) ni del nombre visible del portal.
/// </summary>
public static class PortalCodes
{
    public const string ControlVacaciones = "control-vacaciones";
    public const string Remuneraciones = "remuneraciones";
    public const string GestionMaestros = "gestion-maestros";

    public static string For(PortalArea area) => area switch
    {
        PortalArea.ControlVacaciones => ControlVacaciones,
        PortalArea.Remuneraciones => Remuneraciones,
        PortalArea.GestionMaestros => GestionMaestros,
        _ => throw new ArgumentOutOfRangeException(nameof(area))
    };
}
