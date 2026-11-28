using Ibr.Application.Remuneraciones;

namespace Ibr.Web.Components.Portals.Remuneraciones;

/// <summary>Colaborador y periodo elegidos en el selector común de las páginas de Remuneraciones.</summary>
public sealed record EmpleadoSeleccionDto(EmpleadoWorkbenchDto? Empleado, string? Periodo);
