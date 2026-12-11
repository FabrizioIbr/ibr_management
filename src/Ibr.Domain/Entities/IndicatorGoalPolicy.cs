namespace Ibr.Domain.Entities;

/// <summary>Metas organizacionales aplicables a ciclos cuya apertura ocurra desde VigenteDesde.</summary>
public sealed class IndicatorGoalPolicy
{
    public DateOnly VigenteDesde { get; set; }
    public decimal ObjetivoPlanificacion { get; set; }
    public decimal ObjetivoRegistroBuk { get; set; }
    public decimal ObjetivoGoce { get; set; }
    public DateTime CreadoEl { get; set; }
    public string CreadoPor { get; set; } = string.Empty;
    public string? Nota { get; set; }
}
