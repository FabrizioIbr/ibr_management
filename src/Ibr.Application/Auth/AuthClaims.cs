namespace Ibr.Application.Auth;

/// <summary>
/// Nombres de los claims propios de la sesión. La web los emite y <c>ConfiguredCookieEvents</c>
/// los revalida, así que ambos lados deben leer de aquí.
/// </summary>
public static class AuthClaims
{
    /// <summary>Empleado real de la cuenta (no cambia durante una suplantación).</summary>
    public const string EmployeeId = "employee_id";

    /// <summary>Almacén de origen de la cuenta (ver <see cref="AuthUserStore"/>).</summary>
    public const string UserStore = "user_store";

    /// <summary>Sujeto de Entra ID con formato <c>{tid}:{oid}</c>.</summary>
    public const string ExternalSubject = "external_subject";

    /// <summary><c>true</c> si la cuenta puede usar el modo Camaleón.</summary>
    public const string CanImpersonate = "can_impersonate";

    /// <summary>Empleado suplantado; manda sobre <see cref="EmployeeId"/> mientras exista.</summary>
    public const string ImpersonatedEmployeeId = "impersonated_employee_id";

    /// <summary>Nombre del empleado suplantado, para la barra de advertencia.</summary>
    public const string ImpersonatedName = "impersonated_name";

    /// <summary>Id del registro de auditoría en <c>Log_Impersonation</c>.</summary>
    public const string ImpersonationLogId = "impersonation_log_id";

    /// <summary>Fin de la ventana vigente, en UTC (solo caché para la UI; el log manda).</summary>
    public const string ImpersonationExpiresAt = "impersonation_expires_at";

    /// <summary>Renovaciones concedidas (solo caché para la UI; el log manda).</summary>
    public const string ImpersonationRenewals = "impersonation_renewals";
}
