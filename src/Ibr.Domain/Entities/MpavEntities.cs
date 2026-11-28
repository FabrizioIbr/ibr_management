namespace Ibr.Domain.Entities;

/// <summary>
/// Periodo MPAV. Guarda T, r y el avance A persistidos (no calculados al vuelo) para que
/// replan() sea determinista e idempotente. Todos los días se guardan en centésimas.
/// </summary>
public class MpavPeriod
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public string PeriodLabel { get; set; } = null!;
    public int TotalCents { get; set; }
    public int UsedCents { get; set; }
    public int ReservedCents { get; set; }
    public int AccruedTodayCents { get; set; }
    public int AdvanceCents { get; set; }
    public bool DecimalConsumed { get; set; }
    public DateOnly PeriodStartDate { get; set; }
    public DateOnly MaxGoceDate { get; set; }
    /// <summary>Modo con el que se generó la secuencia (FRACCIONAMIENTO, FLEX, …).</summary>
    public string Mode { get; set; } = "FRACCIONAMIENTO";
    /// <summary>Token de concurrencia optimista (se incrementa en cada escritura).</summary>
    public int Version { get; set; }
    /// <summary>rowversion real de SQL Server para concurrencia entre instancias.</summary>
    public byte[]? RowVersion { get; set; }
    /// <summary>Hash del snapshot de T desde C4 para detectar deriva.</summary>
    public string? SnapshotC4Hash { get; set; }
    public DateTime? SnapshotC4CalculatedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public ICollection<MpavBlock> Blocks { get; set; } = new List<MpavBlock>();
}

/// <summary>Bloque de planificación MPAV con orden explícito y estado de máquina.</summary>
public class MpavBlock
{
    public int Id { get; set; }
    public int PeriodId { get; set; }
    public int Order { get; set; }
    public int DaysCents { get; set; }
    public string State { get; set; } = "PLANNED";
    public bool IncludesDecimal { get; set; }
    public bool Mandatory { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public MpavPeriod Period { get; set; } = null!;
}

/// <summary>Parámetros MPAV (fila única). Configurables desde BD, nunca en código.</summary>
public class MpavConfig
{
    public int Id { get; set; } = 1;
    public int BloqueA { get; set; } = 7;
    public int BloqueB { get; set; } = 8;
    public int UmbralLibre { get; set; } = 15;
    public int UmbralFlex { get; set; } = 10;
    public int MesesUrgAlta { get; set; } = 3;
    public int MesesUrgMedia { get; set; } = 6;
    public int MaxAdelanto { get; set; } = 0;
    public bool PermiteAdelanto { get; set; } = true;
    public bool PermiteCancelarObligatorio { get; set; }
    public bool PermiteCancelarAprobado { get; set; } = true;
    public DateTime UpdatedAt { get; set; }
}

/// <summary>Auditoría before/after de cada replan o cancelación.</summary>
public class MpavAudit
{
    public long Id { get; set; }
    public int PeriodId { get; set; }
    public string Action { get; set; } = null!;
    public string Reason { get; set; } = null!;
    public string Actor { get; set; } = null!;
    public string BeforeJson { get; set; } = null!;
    public string AfterJson { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
}
