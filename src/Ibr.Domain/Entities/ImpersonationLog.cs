namespace Ibr.Domain.Entities;

/// <summary>
/// Bitácora de suplantaciones (<c>Log_Impersonation</c>): quién vio el sistema como quién y desde
/// cuándo. No tiene claves foráneas a propósito: el registro debe sobrevivir aunque la cuenta o el
/// empleado se eliminen después.
/// </summary>
public class ImpersonationLog
{
    public int ImpersonationId { get; set; }

    /// <summary>Cuenta de <c>Usuarios</c> que inició la suplantación (el super administrador).</summary>
    public int AdminUserId { get; set; }

    /// <summary>Empleado cuya vista se adoptó (<c>Empleados.EmployeeID</c>).</summary>
    public int ImpersonatedEmployeeId { get; set; }

    /// <summary>Inicio de la suplantación, en UTC.</summary>
    public DateTime StartedAt { get; set; }

    /// <summary>Cuenta resuelta para el empleado suplantado (Usuarios.UserID).</summary>
    public int? ResolvedAppUserId { get; set; }

    /// <summary>Vínculo al que apunta la cuenta resuelta (puede diferir del empleado seleccionado).</summary>
    public int? ResolvedEmployeeId { get; set; }

    /// <summary>Modo de resolución: Exact o SamePerson.</summary>
    public string? ResolutionMode { get; set; }

    /// <summary>IP de origen del inicio de la suplantación.</summary>
    public string? Ip { get; set; }

    /// <summary>Renovaciones concedidas (0 a <c>Auth:ImpersonationMaxRenewals</c>).</summary>
    public int Renewals { get; set; }

    /// <summary>Motivo del cierre: manual, expirada o huerfana. NULL mientras sigue activa.</summary>
    public string? CloseReason { get; set; }

    /// <summary>Fin de la suplantación, en UTC. NULL mientras sigue activa.</summary>
    public DateTime? EndedAt { get; set; }
}
