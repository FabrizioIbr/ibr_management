namespace Ibr.Domain.Entities;

/// <summary>Estado/cursor de sincronización de un módulo de Zoho. PK: Modulo.</summary>
public class ZohoSyncEstado
{
    public string Modulo { get; set; } = null!;
    public DateTime? UltimoModifiedTime { get; set; }
    public DateTime? UltimaCorridaOkEl { get; set; }
    public DateTime? SyncCompletoEl { get; set; }
    public string? CursorCampo { get; set; }
    public DateTime? CursorValor { get; set; }
    public string? UltimoError { get; set; }
}

/// <summary>Bitácora de una corrida de sincronización de Zoho.</summary>
public class ZohoSyncLog
{
    public long SyncID { get; set; }
    public int? IntegrationRunID { get; set; }
    public string Modulo { get; set; } = null!;
    public string Modo { get; set; } = null!;
    public DateTime IniciadoEl { get; set; }
    public DateTime? FinalizadoEl { get; set; }
    public DateTime? DesdeModifiedTime { get; set; }
    public DateTime? HastaModifiedTime { get; set; }
    public int Leidos { get; set; }
    public int Insertados { get; set; }
    public int Actualizados { get; set; }
    public int Omitidos { get; set; }
    public bool Exito { get; set; }
    public string? Error { get; set; }
    public string? Detalle { get; set; }
    public string? Documento { get; set; }
    public string? CursorCampo { get; set; }
}

public static class ZohoSyncModo
{
    public const string Documento = "Documento";
    public const string Incremental = "Incremental";
    public const string Completo = "Completo";
}

public static class ZohoSyncModulo
{
    public const string Kardex = "Kardex";
    public const string Solicitudes = "Solicitudes";
    public const string PortalExterno = "PortalExterno";
}
