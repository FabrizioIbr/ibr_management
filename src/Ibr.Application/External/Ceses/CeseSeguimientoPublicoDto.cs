namespace Ibr.Application.External.Ceses;

/// <summary>Contrato explícito de información pública del seguimiento de cese.</summary>
public sealed class CeseSeguimientoPublicoDto
{
    public string NombreExtrabajador { get; init; } = string.Empty;
    public string Empresa { get; init; } = string.Empty;
    public DateOnly? FechaCese { get; init; }
    public DateTime? UltimaActualizacion { get; init; }
    public string EstadoActual { get; init; } = string.Empty;
    public IReadOnlyList<EtapaPublicaDto> Etapas { get; init; } = [];
    public IReadOnlyList<SolicitudPublicaDto> Solicitudes { get; init; } = [];
    public IReadOnlyList<EquipoPublicoDto> Equipos { get; init; } = [];
    public IReadOnlyList<AvanceEtapaDto> Avance { get; init; } = [];
    public LiquidacionPublicaDto Liquidacion { get; init; } = new();
}

/// <summary>Etapa del avance público. Solo se completa con datos persistidos reales.</summary>
public sealed class AvanceEtapaDto
{
    public string Titulo { get; init; } = string.Empty;
    public string Estado { get; init; } = string.Empty;
    public DateOnly? Fecha { get; init; }
}

public sealed class EtapaPublicaDto
{
    public string Titulo { get; init; } = string.Empty;
    public string Mensaje { get; init; } = string.Empty;
    public DateTime? Fecha { get; init; }
    public bool Completada { get; init; }
}

public sealed class SolicitudPublicaDto
{
    public string Referencia { get; init; } = string.Empty;
    public string Tipo { get; init; } = string.Empty;
    public string Estado { get; init; } = string.Empty;
    public bool Finalizada { get; init; }
    public DateTime? ActualizadaEl { get; init; }
    public IReadOnlyList<EtapaPublicaDto> Etapas { get; init; } = [];
}

public sealed class EquipoPublicoDto
{
    public string Tipo { get; init; } = string.Empty;
    public string Estado { get; init; } = string.Empty;
    public DateOnly? FechaDevolucion { get; init; }
}

public sealed class LiquidacionPublicaDto
{
    public bool? Corresponde { get; init; }
    public string EstadoLiberacion { get; init; } = string.Empty;
    public DateOnly? FechaLiberacion { get; init; }
    public string EstadoPago { get; init; } = string.Empty;
    public DateOnly? FechaPago { get; init; }
    public DateTime? UltimaActualizacion { get; init; }
}
