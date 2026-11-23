namespace Ibr.Application.Auth;

/// <summary>
/// Resuelve una identidad de Microsoft Entra ID contra la tabla <c>Usuarios</c>. No existe login
/// con contraseña: la única credencial es el token de Entra ID.
/// </summary>
public interface IAuthService
{
    /// <summary>
    /// Busca la cuenta por correo corporativo (o correo Buk), la vincula la primera vez con
    /// <paramref name="tenantId"/>:<paramref name="objectId"/> y devuelve sus datos de sesión.
    /// Devuelve <c>null</c> si no existe, está inactiva o el vínculo pertenece a otra identidad.
    /// </summary>
    Task<AuthenticatedUserDto?> ResolveEntraUserAsync(
        string tenantId,
        string objectId,
        string email,
        CancellationToken cancellationToken = default);
}
