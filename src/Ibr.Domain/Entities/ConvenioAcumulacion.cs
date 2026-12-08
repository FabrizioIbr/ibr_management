namespace Ibr.Domain.Entities;

/// <summary>
/// Convenio de acumulación. Un convenio no crea derechos ni descuenta días; un histórico sin
/// documento firmado no otorga protección indemnizatoria automáticamente.
/// </summary>
public class ConvenioAcumulacion
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }

    /// <summary>Movimiento real de vencimiento AC-VN. Nulo si solo existe evidencia en Ledger.</summary>
    public int? MovementId { get; set; }

    /// <summary>Documento legal acreditable. No se inventa para históricos.</summary>
    public string? NumeroDocumentoLegal { get; set; }

    public string PeriodoAcumulado { get; set; } = null!;
    public decimal DiasAcumulados { get; set; }

    /// <summary>Nula en registros históricos sin documento; obligatoria para convenios nuevos.</summary>
    public DateOnly? FechaDocumento { get; set; }

    public bool DocumentoSubidoBuk { get; set; }
    public bool DocumentoFirmado { get; set; }
    public string Estado { get; set; } = "Activo";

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

/// <summary>
/// Estado contable de un registro histórico, independiente de su estado documental.
/// </summary>
public static class EstadoContableHistorico
{
    public const string PendienteAplicacion = "PendienteAplicacion";
    public const string YaContabilizado = "YaContabilizado";
    public const string SinImpacto = "SinImpacto";
    public const string Revertido = "Revertido";

    public static readonly IReadOnlyList<string> Valores =
        [PendienteAplicacion, YaContabilizado, SinImpacto, Revertido];
}
