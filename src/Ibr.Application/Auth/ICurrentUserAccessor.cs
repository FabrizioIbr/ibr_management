namespace Ibr.Application.Auth;

/// <summary>
/// Único punto donde se decide "quién es el usuario para autorizar". Hoy devuelve el actor de la
/// sesión; el bloque 3B cambiará SOLO la implementación para resolver el usuario efectivo
/// (suplantado) sin tocar políticas ni controladores.
/// </summary>
public interface ICurrentUserAccessor
{
    /// <summary>Cuenta de aplicación con la que se evalúan portal y recursos.</summary>
    int? UserId { get; }

    /// <summary>Empleado de la sesión (actor hoy; efectivo en 3B).</summary>
    int? EmployeeId { get; }
}
