namespace Ibr.Application.Users;

/// <summary>Datos mínimos de un usuario para selectores: sin correo ni identidad externa.</summary>
/// <remarks>
/// <c>PositionName</c> es opcional porque proviene del catálogo legado <c>Positions</c>, que puede
/// no existir en la instalación. Un <c>null</c> significa «cargo legacy no disponible», nunca «sin cargo».
/// </remarks>
public sealed record UserSummaryDto(
    int Id,
    string FullName,
    string? PositionName);
