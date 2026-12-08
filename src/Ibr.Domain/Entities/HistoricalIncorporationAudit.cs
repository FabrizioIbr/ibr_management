namespace Ibr.Domain.Entities;

/// <summary>
/// Auditoría de la incorporación documental histórica de compras y acumulaciones. No es un
/// movimiento contable: registra qué evidencia se incorporó, por quién y con qué resultado.
/// Tabla <c>Remuneraciones_Historico_Auditoria</c>.
/// </summary>
public class HistoricalIncorporationAudit
{
    public int Id { get; set; }
    public string Action { get; set; } = null!;
    public string Actor { get; set; } = null!;
    public string Tipo { get; set; } = null!;
    public string SourceRecordKey { get; set; } = null!;
    public int EmployeeId { get; set; }
    public string Period { get; set; } = null!;
    public decimal Days { get; set; }
    public int? MovementId { get; set; }
    public string? Detail { get; set; }
    public DateTime Date { get; set; }

    public Employee Employee { get; set; } = null!;
}

public static class HistoricalIncorporationAction
{
    public const string Incorporar = "INCORPORAR_HISTORICO";
    public const string Omitir = "OMITIR_HISTORICO";
    public const string Documentar = "DOCUMENTAR_HISTORICO";
}
