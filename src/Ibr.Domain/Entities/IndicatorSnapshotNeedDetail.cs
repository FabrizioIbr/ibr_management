namespace Ibr.Domain.Entities;

/// <summary>Obligación crítica congelada para una línea base, trazable hasta su fila del Ledger.</summary>
public sealed class IndicatorSnapshotNeedDetail
{
    public long DetailId { get; set; }
    public int SnapshotId { get; set; }
    public int EmployeeId { get; set; }
    public int LedgerId { get; set; }
    public string Periodo { get; set; } = null!;
    public string? VinculoLaboralId { get; set; }
    public string? EarningPeriodId { get; set; }
    public string Bolsa { get; set; } = null!;
    public DateOnly FechaVencimiento { get; set; }
    public string Clasificacion { get; set; } = null!;
    public decimal DiasNecesarios { get; set; }
    public DateOnly InicioHorizonte { get; set; }
    public DateOnly FinHorizonte { get; set; }

    /// <summary>Identidad determinista de la necesidad; no depende de la foto ni del ciclo.</summary>
    public string? NeedKey { get; set; }
}
