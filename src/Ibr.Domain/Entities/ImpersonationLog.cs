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

    /// <summary>Fin de la suplantación, en UTC. NULL mientras sigue activa.</summary>
    public DateTime? EndedAt { get; set; }
}
