namespace Ibr.Domain.Entities;

/// <summary>
/// Excepción explícita de una captura provisional de Indicadores. Nunca representa días cero:
/// si el importe no puede determinarse, se marca <see cref="DiasIndeterminados"/>.
/// </summary>
public sealed class IndicatorCaptureException
{
    public long ExceptionId { get; set; }
    public int? CaptureId { get; set; }
    public short Anio { get; set; }
    public byte Mes { get; set; }
    public string CicloHito { get; set; } = null!;
    public short VersionCalculo { get; set; } = 2;
    public short CapturaVersion { get; set; } = 1;
    public DateOnly? FechaFotografia { get; set; }
    public int EmployeeId { get; set; }
    public string TipoExcepcion { get; set; } = null!;
    public string Estado { get; set; } = "Indeterminada";
    public string Motivo { get; set; } = null!;
    public string? VinculoLaboralId { get; set; }
    public string? EarningPeriodId { get; set; }
    public string? Periodo { get; set; }
    public string? Bolsa { get; set; }
    public DateOnly? FechaVencimiento { get; set; }
    public string? NeedKey { get; set; }
    public decimal? DiasConocidos { get; set; }
    public bool DiasIndeterminados { get; set; } = true;
    public string? Evidencia { get; set; }
    public DateTime DetectadoEnUtc { get; set; }
    public DateTime? ResueltoEnUtc { get; set; }
    public string? ResueltoPor { get; set; }
    public long? EvaluacionOrigenId { get; set; }
    public long? EvaluacionResolucionId { get; set; }

    public Employee Employee { get; set; } = null!;
}


