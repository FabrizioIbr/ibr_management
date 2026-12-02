using Ibr.Application.External.Ceses;

namespace Ibr.Application.External.Ceses;

public sealed class ExternalAccessStatusDto
{
    public long AccesoID { get; init; }
    public string Estado { get; init; } = string.Empty;
    public string? CorreoEnmascarado { get; init; }
    public DateTime? ExpiraEl { get; init; }
    public DateTime? CreadoEl { get; init; }
    public DateTime? VerificadoEl { get; init; }
    public DateTime? UltimoAccesoEl { get; init; }
    public DateTime? InvitacionEnviadaEl { get; init; }
    public DateTime? RevocadoEl { get; init; }
    public string? MotivoRevocacion { get; init; }
    public int Consultas { get; init; }
    public bool TieneCorreo { get; init; }
}

public sealed class ExternalAccessIssuedDto
{
    public ExternalAccessStatusDto Estado { get; init; } = new();
    public string Link { get; init; } = string.Empty;
}

public sealed class ExternalTokenInfoDto
{
    public string Estado { get; init; } = string.Empty;
    public string? CorreoEnmascarado { get; init; }
    public DateTime? ExpiraEl { get; init; }
}

public sealed class ExternalSessionDataDto
{
    public long AccesoID { get; init; }
    public int CesadoProcesoID { get; init; }
    public CeseSeguimientoPublicoDto Seguimiento { get; init; } = new();
}

public sealed class ExternalCesesAccessException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

public interface IExternalCesesAccessService
{
    Task<ExternalAccessStatusDto?> GetStatusAsync(int cesadoProcesoId, CancellationToken cancellationToken = default);
    Task<ExternalAccessIssuedDto> GenerateAsync(
        int cesadoProcesoId,
        string correoPersonal,
        string actor,
        CancellationToken cancellationToken = default);
    Task<ExternalAccessIssuedDto> SendInvitationAsync(
        int cesadoProcesoId,
        string correoPersonal,
        string actor,
        CancellationToken cancellationToken = default);
    Task RevokeAsync(int cesadoProcesoId, string motivo, string actor, CancellationToken cancellationToken = default);
    Task<ExternalTokenInfoDto?> DescribeTokenAsync(string rawToken, CancellationToken cancellationToken = default);
    Task RequestOtpAsync(string rawToken, CancellationToken cancellationToken = default);
    Task<ExternalSessionDataDto?> VerifyOtpAsync(string rawToken, string code, CancellationToken cancellationToken = default);
    Task<ExternalSessionDataDto?> GetAuthorizedAsync(long accesoId, CancellationToken cancellationToken = default);
    Task LogAsync(long? accesoId, int? cesadoProcesoId, string ruta, string resultado, string? ip, string? userAgent, CancellationToken cancellationToken = default);
}
