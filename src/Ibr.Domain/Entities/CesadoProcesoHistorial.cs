namespace Ibr.Domain.Entities;

/// <summary>Bitácora inmutable del expediente. <see cref="EventoClave"/> evita duplicados al reintentar.</summary>
public class CesadoProcesoHistorial
{
    public long CesadoProcesoHistorialID { get; set; }
    public int CesadoProcesoID { get; set; }

    public string EventoClave { get; set; } = null!;
    public string TipoEvento { get; set; } = null!;
    public string? Campo { get; set; }
    public string? ValorAnterior { get; set; }
    public string? ValorNuevo { get; set; }
    public string? EstadoAnterior { get; set; }
    public string? EstadoNuevo { get; set; }
    public string? Motivo { get; set; }
    public string Origen { get; set; } = CesadoProcesoHistorialOrigen.Sistema;
    public string? Usuario { get; set; }
    public DateTime FechaEvento { get; set; }
    public string? MensajePublico { get; set; }
    public bool EsPublico { get; set; }

    public CesadoProceso CesadoProceso { get; set; } = null!;
}

public static class CesadoProcesoHistorialOrigen
{
    public const string Manual = "Manual";
    public const string Buk = "BUK";
    public const string Zoho = "Zoho";
    public const string Sistema = "Sistema";
    public const string Excel = "Excel";

    public static readonly IReadOnlyList<string> All = [Manual, Buk, Zoho, Sistema, Excel];
}
