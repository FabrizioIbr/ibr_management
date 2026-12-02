namespace Ibr.Application.Auth;

public sealed record AuthenticatedUserDto(
    int Id,
    string Email,
    string FullName)
{
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>Empleado vinculado en la tabla Usuarios (base del filtrado jerárquico).</summary>
    public int? EmployeeId { get; init; }

    /// <summary>Almacén del que salió la cuenta (<see cref="AuthUserStore"/>).</summary>
    public string Store { get; init; } = AuthUserStore.App;

    /// <summary>Habilita el modo Camaleón: ver el sistema como otro empleado.</summary>
    public bool CanImpersonate { get; init; }
}
