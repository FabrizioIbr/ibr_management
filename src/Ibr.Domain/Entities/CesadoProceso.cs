namespace Ibr.Domain.Entities;

/// <summary>
/// Expediente de cese/liquidación de una relación laboral concreta. La fotografía laboral
/// (fechas, empresa y vínculo) se conserva aunque Empleados.HireDate cambie después.
/// </summary>
public class CesadoProceso
{
    public int CesadoProcesoID { get; set; }
    public int EmployeeID { get; set; }

    public string? Periodo { get; set; }
    public bool? Liquidacion { get; set; }
    public decimal? NetoLbs { get; set; }
    public string? ComentariosRemuneraciones { get; set; }
    public DateOnly? FechaEnvioListaFinanzas { get; set; }
    public string? AdministracionPunto { get; set; }
    public DateOnly? FechaLiberacionAdmin { get; set; }
    public bool MacrosEnviadasFinanzas { get; set; }
    public DateOnly? FechaEnvioMacrosFinanzas { get; set; }
    public DateOnly? FechaPago { get; set; }
    public bool EnviadoPorPlataforma { get; set; }
    public bool TieneActivoEmpresa { get; set; }
    public bool TieneDescuentoEquipo { get; set; }

    public DateTime? ActualizadoEl { get; set; }
    public string? ActualizadoPor { get; set; }

    /// <summary>Auto (BUK) o Excel (importación operativa).</summary>
    public string Origen { get; set; } = "Auto";
    public bool SeguimientoActivo { get; set; } = true;
    public string? DesactivadoPor { get; set; }
    public DateTime? DesactivadoEl { get; set; }
    public string? MotivoDesactivacion { get; set; }

    // Fotografía laboral del expediente.
    public DateOnly? FechaIngreso { get; set; }
    public DateOnly? FechaCese { get; set; }
    public int? CompanyID { get; set; }
    public string? VinculoLaboralId { get; set; }
    public string? MotivoCese { get; set; }

    /// <summary>SHA-256 de EmployeeID|FechaIngreso|FechaCese|CompanyID.</summary>
    public string? ExpedienteClave { get; set; }

    /// <summary>Fila cruda importada (Excel/JSON) como evidencia.</summary>
    public string? DatosOrigenJson { get; set; }
    public string? HashOrigen { get; set; }

    // Verificación y estado.
    public string EstadoGeneral { get; set; } = CesadoProcesoEstado.Abierto;
    public string EstadoVerificacionBUK { get; set; } = CesadoProcesoEstado.SinVerificar;
    public string EstadoVerificacionActivos { get; set; } = CesadoProcesoEstado.SinVerificar;
    public bool? TieneActivoVerificado { get; set; }
    public DateTime? FechaVerificacionBUK { get; set; }
    public DateTime? FechaVerificacionActivos { get; set; }
    public string? VerificadoBUKPor { get; set; }
    public string? VerificadoActivosPor { get; set; }
    public string? ObservacionVerificacion { get; set; }

    public DateTime CreadoEl { get; set; }
    public string? CreadoPor { get; set; }
    public byte[]? RowVersion { get; set; }

    public Employee Employee { get; set; } = null!;
    public Company? Company { get; set; }
    public ICollection<CesadoProcesoActivo> Activos { get; set; } = new List<CesadoProcesoActivo>();
    public ICollection<CesadoProcesoHistorial> Historial { get; set; } = new List<CesadoProcesoHistorial>();
    public ICollection<TrasladoActivos> Traslados { get; set; } = new List<TrasladoActivos>();
    public ICollection<PortalExternoAcceso> AccesosExternos { get; set; } = new List<PortalExternoAcceso>();
}
