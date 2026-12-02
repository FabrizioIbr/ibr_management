namespace Ibr.Application.Users;

/// <summary>
/// Fila del directorio legacy de usuarios (<c>Users</c>).
/// <paramref name="PositionName"/> puede ser <c>null</c>: el catálogo <c>Positions</c> es legado y
/// puede no existir en la instalación (ver docs/database/13-decisiones-arquitectonicas.md §4).
/// </summary>
public sealed record UserDto(
    int Id,
    string FullName,
    string Email,
    string? PositionName);
