namespace Ibr.Domain.Entities;

/// <summary>Control transaccional y auditable de una fotografía oficial del ciclo.</summary>
public sealed class IndicatorCaptureManifest
{
    public int CaptureId { get; set; }
    public short Anio { get; set; }
    public byte Mes { get; set; }
    public string CicloHito { get; set; } = null!;
    public short VersionCalculo { get; set; }
    public DateOnly? FechaFotografia { get; set; }
    public decimal ObjetivoPlanificacion { get; set; } = 100m;
    public decimal ObjetivoRegistroBuk { get; set; } = 95m;
    public decimal ObjetivoGoce { get; set; } = 50m;
    public DateOnly InicioHorizonte { get; set; }
    public DateOnly FinHorizonte { get; set; }
    public DateOnly FechaProgramada { get; set; }
    public DateOnly FechaReferencia { get; set; }
    public DateTime? FechaCapturaUtc { get; set; }
    public string Estado { get; set; } = "Iniciada";
    public int UniversoEsperado { get; set; }
    public int FilasCapturadas { get; set; }
    public int UniversoEvaluado { get; set; }
    public int UniversoIndeterminado { get; set; }
    public int UniversoExcluidoJustificado { get; set; }
    public short CapturaVersion { get; set; } = 1;
    public bool Finalizada { get; set; }
}
