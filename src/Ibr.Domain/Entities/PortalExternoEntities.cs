namespace Ibr.Domain.Entities;

/// <summary>Acceso de un extrabajador al portal externo. Se identifica por token hash + OTP, nunca por DNI.</summary>
public class PortalExternoAcceso
{
    public long AccesoID { get; set; }
    public string Portal { get; set; } = null!;
    public int EmployeeID { get; set; }
    public int? CesadoProcesoID { get; set; }

    public byte[] TokenHash { get; set; } = null!;
    public byte[] CodigoHash { get; set; } = null!;
    public byte[] CodigoSalt { get; set; } = null!;
    public string? CorreoEnmascarado { get; set; }
    public string? CorreoDestino { get; set; }

    public string Estado { get; set; } = PortalExternoAccesoEstado.Pendiente;
    public DateTime ExpiraEl { get; set; }
    public DateTime? CodigoExpiraEl { get; set; }
    public DateTime? CodigoEnviadoEl { get; set; }
    public byte Intentos { get; set; }
    public DateTime? VerificadoEl { get; set; }
    public DateTime? UltimoAccesoEl { get; set; }
    public DateTime? ConsumidoEl { get; set; }
    public DateTime? RevocadoEl { get; set; }
    public string? RevocadoPor { get; set; }
    public string? MotivoRevocacion { get; set; }
    public DateTime CreadoEl { get; set; }
    public string? IpSolicitud { get; set; }

    public Employee Employee { get; set; } = null!;
    public CesadoProceso? CesadoProceso { get; set; }
    public ICollection<PortalExternoConsultaLog> Consultas { get; set; } = new List<PortalExternoConsultaLog>();
}

/// <summary>Auditoría de cada consulta externa.</summary>
public class PortalExternoConsultaLog
{
    public long ConsultaID { get; set; }
    public DateTime FechaHora { get; set; }
    public string Portal { get; set; } = null!;
    public string Ip { get; set; } = null!;
    public byte[]? DocumentoHash { get; set; }
    public string Resultado { get; set; } = null!;
    public string? UserAgent { get; set; }
    public long? AccesoID { get; set; }
    public int? CesadoProcesoID { get; set; }
    public string? Ruta { get; set; }

    public PortalExternoAcceso? Acceso { get; set; }
    public CesadoProceso? CesadoProceso { get; set; }
}

public static class PortalExternoAccesoEstado
{
    public const string Pendiente = "Pendiente";
    public const string Verificado = "Verificado";
    public const string Expirado = "Expirado";
    public const string Revocado = "Revocado";
    public const string Consumido = "Consumido";

    public static readonly IReadOnlyList<string> All =
        [Pendiente, Verificado, Expirado, Revocado, Consumido];
}
