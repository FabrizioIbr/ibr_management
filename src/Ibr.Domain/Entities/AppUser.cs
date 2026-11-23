namespace Ibr.Domain.Entities;

/// <summary>Cuenta de acceso a la aplicación, enlazada opcionalmente a un empleado de Buk.</summary>
public class AppUser
{
    public int UserId { get; set; }
    public int? EmployeeId { get; set; }
    public string Email { get; set; } = null!;
    public string? EmailCorporativo { get; set; }

    /// <summary>Proveedor de identidad externo; hoy solo <c>EntraId</c>. NULL = cuenta sin vínculo.</summary>
    public string? ExternalProvider { get; set; }

    /// <summary>Sujeto del token, con formato <c>{tid}:{oid}</c>. NULL = cuenta sin vínculo.</summary>
    public string? ExternalSubject { get; set; }

    /// <summary>Qué caminos de acceso admite la cuenta (ver <see cref="AppUserAuthentication"/>).</summary>
    public string AuthenticationSource { get; set; } = AppUserAuthentication.Local;

    /// <summary>
    /// Solo para super administradores: permite ver el sistema como otro empleado sin cerrar la
    /// sesión de Microsoft. Cada uso queda en <c>Log_Impersonation</c>.
    /// </summary>
    public bool CanImpersonate { get; set; }

    public string? AppRole { get; set; } = "Empleado";
    public bool? IsActive { get; set; } = true;
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    public Employee? Employee { get; set; }
    public ICollection<Role> Roles { get; set; } = new List<Role>();
}
