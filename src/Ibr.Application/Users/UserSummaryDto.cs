namespace Ibr.Application.Users;

/// <summary>Datos mínimos de un usuario para selectores: sin correo ni identidad externa.</summary>
public sealed record UserSummaryDto(
    int Id,
    string FullName,
    string PositionName);
