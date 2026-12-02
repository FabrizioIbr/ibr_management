namespace Ibr.Application.Auth;

/// <summary>
/// Parámetros de seguridad de la autenticación local. Se leen de la sección <c>Auth</c> de la
/// configuración; ningún valor de aquí es secreto.
/// </summary>
public sealed class SecurityOptions
{
    public const string SectionName = "Auth";

    /// <summary>
    /// Nombre de la cookie de sesión. En producción debe conservar el prefijo <c>__Host-</c>
    /// (obliga a Secure, Path=/ y sin Domain). En Development se usa otro nombre porque el perfil
    /// <c>http</c> de launchSettings no sirve HTTPS y el navegador rechazaría el prefijo.
    /// </summary>
    public string CookieName { get; set; } = "__Host-ibr.auth";

    /// <summary>Minutos de inactividad antes de cerrar la sesión.</summary>
    public int IdleMinutes { get; set; } = 30;

    /// <summary>Horas de vida máxima de una sesión, aunque el usuario esté activo.</summary>
    public int AbsoluteHours { get; set; } = 8;

    /// <summary>
    /// Segundos que se memoriza el contexto efectivo. Corto para que desactivar la cuenta
    /// efectiva deniegue en el siguiente ciclo sin esperar al cierre del circuito.
    /// </summary>
    public int EffectiveContextSeconds { get; set; } = 60;

    /// <summary>Minutos de cada ventana de suplantación antes de renovar.</summary>
    public int ImpersonationWindowMinutes { get; set; } = 30;

    /// <summary>Renovaciones máximas; con 30 min y 2, el tope absoluto es 90 min.</summary>
    public int ImpersonationMaxRenewals { get; set; } = 2;

    /// <summary>Minutos entre revalidaciones de la cuenta contra la base de datos.</summary>
    public int RevalidationMinutes { get; set; } = 5;

    /// <summary>Fallos de contraseña consecutivos antes de bloquear temporalmente la cuenta.</summary>
    public int MaxFailedAttempts { get; set; } = 5;

    /// <summary>Minutos de bloqueo al superar <see cref="MaxFailedAttempts"/>.</summary>
    public int LockoutMinutes { get; set; } = 15;
}
