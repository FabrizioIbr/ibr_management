namespace Ibr.Domain.Entities;

/// <summary>
/// Acuerdo de compra de días. Los registros históricos ya contabilizados usan
/// <see cref="EsHistorico"/> y <see cref="EstadoContable"/> para no volver a descontar saldo al
/// completar documentación o reejecutar sincronizaciones.
/// </summary>
public class AcuerdoCompra
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }

    /// <summary>Movimiento real que reconoce la compra. Nulo si solo existe en el Ledger.</summary>
    public int? MovementId { get; set; }

    /// <summary>Documento legal acreditable. No se inventa para históricos.</summary>
    public string? NumeroDocumentoLegal { get; set; }

    public string PeriodoComprado { get; set; } = null!;
    public decimal DiasComprados { get; set; }
    public decimal? MontoPagado { get; set; }

    /// <summary>Nula en registros históricos sin documento; obligatoria para acuerdos nuevos.</summary>
    public DateOnly? FechaDocumento { get; set; }

    public bool DocumentoSubidoBuk { get; set; }
    public bool DocumentoFirmado { get; set; }
    public string Estado { get; set; } = "Aprobado";

    public bool EsHistorico { get; set; }

    /// <summary>Ver <see cref="EstadoContableHistorico"/>.</summary>
    public string? EstadoContable { get; set; }

    /// <summary>Clave estable del registro de origen (archivo/hoja/fila normalizados).</summary>
    public string? SourceRecordKey { get; set; }

    public string? VinculoLaboralId { get; set; }
    public string? EarningPeriodId { get; set; }

    public DateTime CreatedAt { get; set; }

    public Employee Employee { get; set; } = null!;
}
