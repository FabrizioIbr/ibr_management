using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Ibr.Application.Ceses;
using Ibr.Application.External;
using Ibr.Application.External.Ceses;
using Ibr.Application.Mail;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Ceses;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.External.Ceses;

internal sealed class ExternalCesesAccessService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    ICesadoService cesados,
    IMailService mail,
    IOptions<ExternalCesesOptions> options,
    IOptions<PublicPortalOptions> publicPortal,
    TimeProvider clock) : IExternalCesesAccessService
{
    private const string Portal = "CesesLiquidaciones";
    private const int IbrCompanyId = 2;

    public async Task<ExternalAccessStatusDto?> GetStatusAsync(int cesadoProcesoId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var acceso = await db.PortalExternoAccesos.AsNoTracking()
            .Where(item => item.CesadoProcesoID == cesadoProcesoId && item.Portal == Portal)
            .OrderByDescending(item => item.CreadoEl)
            .FirstOrDefaultAsync(cancellationToken);
        if (acceso is null) return null;
        var consultas = await db.PortalExternoConsultaLogs.AsNoTracking()
            .CountAsync(item => item.AccesoID == acceso.AccesoID, cancellationToken);
        var invitacionEnviadaEl = await db.CesadoProcesoHistoriales.AsNoTracking()
            .Where(item => item.CesadoProcesoID == cesadoProcesoId
                           && item.Campo == "AccesoExternoInvitacion"
                           && item.FechaEvento >= acceso.CreadoEl)
            .OrderByDescending(item => item.FechaEvento)
            .Select(item => (DateTime?)item.FechaEvento)
            .FirstOrDefaultAsync(cancellationToken);
        return MapStatus(acceso, consultas, invitacionEnviadaEl);
    }

    public async Task<ExternalAccessIssuedDto> GenerateAsync(
        int cesadoProcesoId,
        string correoPersonal,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var correo = NormalizeEmail(correoPersonal);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var cesado = await db.CesadoProcesos.AsNoTracking()
            .Include(item => item.Employee)
            .FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
            ?? throw new ExternalCesesAccessException("not_found", "No se encontró el expediente.");
        if (cesado.CompanyID is not null && cesado.CompanyID != IbrCompanyId)
            throw new ExternalCesesAccessException("not_authorized", "El expediente no pertenece a la empresa IBR.");
        if (!cesado.SeguimientoActivo || string.Equals(cesado.EstadoGeneral, CesadoProcesoEstado.Anulado, StringComparison.OrdinalIgnoreCase))
            throw new ExternalCesesAccessException("inactive", "El expediente está desactivado o anulado.");

        var now = clock.UtcStamp();
        var previous = await db.PortalExternoAccesos
            .Where(item => item.CesadoProcesoID == cesadoProcesoId && item.Portal == Portal
                           && item.Estado != PortalExternoAccesoEstado.Revocado
                           && item.Estado != PortalExternoAccesoEstado.Expirado
                           && item.Estado != PortalExternoAccesoEstado.Consumido)
            .ToListAsync(cancellationToken);
        foreach (var item in previous)
        {
            item.Estado = PortalExternoAccesoEstado.Revocado;
            item.RevocadoEl = now;
            item.RevocadoPor = actor;
            item.MotivoRevocacion = "Reemplazado por un nuevo acceso.";
        }

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var entity = new PortalExternoAcceso
        {
            Portal = Portal,
            EmployeeID = cesado.EmployeeID,
            CesadoProcesoID = cesado.CesadoProcesoID,
            TokenHash = HashToken(token),
            CodigoHash = Array.Empty<byte>(),
            CodigoSalt = Array.Empty<byte>(),
            CorreoDestino = correo,
            CorreoEnmascarado = MaskEmail(correo),
            Estado = PortalExternoAccesoEstado.Pendiente,
            ExpiraEl = now.AddDays(Math.Max(1, options.Value.AccessDays)),
            CreadoEl = now
        };
        db.PortalExternoAccesos.Add(entity);
        await CesesHistorialWriter.AddAsync(
            db, cesado.CesadoProcesoID, TipoEventoCatalogo.Actualizacion, "AccesoExterno", null, entity.CorreoEnmascarado,
            null, null, "Generación de acceso externo", CesadoProcesoHistorialOrigen.Manual, actor, now,
            null, false, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return new ExternalAccessIssuedDto
        {
            Estado = MapStatus(entity, 0),
            Link = BuildLink(token)
        };
    }

    public async Task<ExternalAccessIssuedDto> SendInvitationAsync(
        int cesadoProcesoId,
        string correoPersonal,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var issued = await GenerateAsync(cesadoProcesoId, correoPersonal, actor, cancellationToken);
        var correo = NormalizeEmail(correoPersonal);
        await mail.SendAsync(new MailRequest(
            [correo],
            CesesInvitacionEmail.Subject,
            CesesInvitacionEmail.BuildHtml(issued.Link)), cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await CesesHistorialWriter.AddAsync(
            db, cesadoProcesoId, TipoEventoCatalogo.Actualizacion, "AccesoExternoInvitacion", null, issued.Estado.CorreoEnmascarado,
            null, null, "Invitación externa enviada", CesadoProcesoHistorialOrigen.Manual, actor, clock.UtcStamp(),
            null, false, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return issued;
    }

    public async Task RevokeAsync(int cesadoProcesoId, string motivo, string actor, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(motivo))
            throw new ExternalCesesAccessException("reason_required", "Indica el motivo de la revocación.");
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var accesses = await db.PortalExternoAccesos
            .Where(item => item.CesadoProcesoID == cesadoProcesoId && item.Portal == Portal
                           && item.Estado != PortalExternoAccesoEstado.Revocado)
            .ToListAsync(cancellationToken);
        var now = clock.UtcStamp();
        foreach (var access in accesses)
        {
            access.Estado = PortalExternoAccesoEstado.Revocado;
            access.RevocadoEl = now;
            access.RevocadoPor = actor;
            access.MotivoRevocacion = motivo.Trim();
        }
        if (accesses.Count > 0)
        {
            await CesesHistorialWriter.AddAsync(
                db, cesadoProcesoId, TipoEventoCatalogo.Actualizacion, "AccesoExterno", "Activo", "Revocado",
                null, null, motivo.Trim(), CesadoProcesoHistorialOrigen.Manual, actor, now,
                null, false, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<ExternalTokenInfoDto?> DescribeTokenAsync(string rawToken, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var access = await FindByTokenAsync(db, rawToken, cancellationToken);
        if (access is null) return null;
        return new ExternalTokenInfoDto
        {
            Estado = access.Estado,
            CorreoEnmascarado = access.CorreoEnmascarado,
            ExpiraEl = access.ExpiraEl
        };
    }

    public async Task RequestOtpAsync(string rawToken, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var access = await FindUsableTokenAsync(db, rawToken, cancellationToken);
        if (access is null) throw new ExternalCesesAccessException("invalid_token", "El acceso no es válido.");
        if (string.IsNullOrWhiteSpace(access.CorreoDestino))
            throw new ExternalCesesAccessException("email_missing", "No hay un correo autorizado para este acceso.");

        var now = clock.UtcStamp();
        if (access.CodigoEnviadoEl is not null
            && now < access.CodigoEnviadoEl.Value.AddSeconds(Math.Max(1, options.Value.OtpResendSeconds)))
        {
            throw new ExternalCesesAccessException("otp_wait", "Espera antes de solicitar un nuevo código.");
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var salt = RandomNumberGenerator.GetBytes(16);
        access.CodigoSalt = salt;
        access.CodigoHash = HashCode(code, salt);
        access.CodigoExpiraEl = now.AddMinutes(Math.Max(1, options.Value.OtpMinutes));
        access.CodigoEnviadoEl = now;
        access.Intentos = 0;
        access.Estado = PortalExternoAccesoEstado.Pendiente;
        await db.SaveChangesAsync(cancellationToken);

        await mail.SendAsync(new MailRequest(
            [access.CorreoDestino],
            "Código de verificación",
            $"""
            <p>Tu código de verificación es <strong>{code}</strong>.</p>
            <p>Vence en {options.Value.OtpMinutes} minutos. No compartas este código.</p>
            """), cancellationToken);
    }

    public async Task<ExternalSessionDataDto?> VerifyOtpAsync(string rawToken, string code, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var access = await FindUsableTokenAsync(db, rawToken, cancellationToken);
        if (access is null) throw new ExternalCesesAccessException("invalid_token", "El acceso no es válido.");
        if (access.CodigoExpiraEl is null || clock.UtcStamp() > access.CodigoExpiraEl)
            throw new ExternalCesesAccessException("otp_expired", "El código venció. Solicita uno nuevo.");
        if (access.Intentos >= options.Value.OtpMaxAttempts)
            throw new ExternalCesesAccessException("too_many_attempts", "Se superó el número de intentos.");

        var valid = access.CodigoSalt.Length > 0
                    && CryptographicOperations.FixedTimeEquals(access.CodigoHash, HashCode(code?.Trim() ?? string.Empty, access.CodigoSalt));
        if (!valid)
        {
            access.Intentos++;
            await db.SaveChangesAsync(cancellationToken);
            throw new ExternalCesesAccessException("invalid_code", "El código no es válido.");
        }

        var now = clock.UtcStamp();
        access.Estado = PortalExternoAccesoEstado.Verificado;
        access.VerificadoEl = now;
        access.UltimoAccesoEl = now;
        access.CodigoHash = Array.Empty<byte>();
        access.CodigoSalt = Array.Empty<byte>();
        access.CodigoExpiraEl = null;
        await db.SaveChangesAsync(cancellationToken);
        return await GetAuthorizedAsync(access.AccesoID, cancellationToken);
    }

    public async Task<ExternalSessionDataDto?> GetAuthorizedAsync(long accesoId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var access = await db.PortalExternoAccesos.AsNoTracking()
            .FirstOrDefaultAsync(item => item.AccesoID == accesoId && item.Portal == Portal, cancellationToken);
        if (access is null || access.CesadoProcesoID is null) return null;
        if (access.Estado != PortalExternoAccesoEstado.Verificado
            || access.RevocadoEl is not null
            || access.ExpiraEl <= clock.UtcStamp())
            return null;

        var detail = await cesados.GetAsync(access.CesadoProcesoID.Value, true, cancellationToken);
        if (detail is null || (detail.CompanyID is not null && detail.CompanyID != IbrCompanyId)) return null;
        return new ExternalSessionDataDto
        {
            AccesoID = access.AccesoID,
            CesadoProcesoID = access.CesadoProcesoID.Value,
            Seguimiento = CeseSeguimientoPublicoMapper.Map(detail)
        };
    }

    public async Task LogAsync(
        long? accesoId,
        int? cesadoProcesoId,
        string ruta,
        string resultado,
        string? ip,
        string? userAgent,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.PortalExternoConsultaLogs.Add(new PortalExternoConsultaLog
        {
            FechaHora = clock.UtcStamp(),
            Portal = Portal,
            Ip = string.IsNullOrWhiteSpace(ip) ? "desconocida" : ip[..Math.Min(45, ip.Length)],
            UserAgent = userAgent is null ? null : userAgent[..Math.Min(300, userAgent.Length)],
            AccesoID = accesoId,
            CesadoProcesoID = cesadoProcesoId,
            Ruta = ruta[..Math.Min(200, ruta.Length)],
            Resultado = resultado
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<PortalExternoAcceso?> FindByTokenAsync(IbrDbContext db, string rawToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return null;
        var hash = HashToken(rawToken.Trim());
        return await db.PortalExternoAccesos
            .FirstOrDefaultAsync(item => item.Portal == Portal && item.TokenHash == hash, cancellationToken);
    }

    private async Task<PortalExternoAcceso?> FindUsableTokenAsync(IbrDbContext db, string rawToken, CancellationToken cancellationToken)
    {
        var access = await FindByTokenAsync(db, rawToken, cancellationToken);
        if (access is null) return null;
        if (access.RevocadoEl is not null || access.Estado == PortalExternoAccesoEstado.Revocado) return null;
        if (access.Estado == PortalExternoAccesoEstado.Expirado || access.ExpiraEl <= clock.UtcStamp()) return null;
        return access;
    }

    private string BuildLink(string token)
    {
        var baseUrl = publicPortal.Value.BaseUrl?.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new ExternalCesesAccessException("config", "Falta configurar la URL pública global del portal externo.");
        return $"{baseUrl}/externo/ceses/acceso?t={Uri.EscapeDataString(token)}";
    }

    private static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static byte[] HashCode(string code, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(code, salt, 120_000, HashAlgorithmName.SHA256, 32);

    private static string NormalizeEmail(string email)
    {
        var value = (email ?? string.Empty).Trim().ToLowerInvariant();
        try
        {
            var address = new MailAddress(value);
            if (!string.Equals(address.Address, value, StringComparison.OrdinalIgnoreCase))
                throw new FormatException();
        }
        catch (FormatException)
        {
            throw new ExternalCesesAccessException("invalid_email", "El correo personal no es válido.");
        }
        return value;
    }

    private static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 0) return "***";
        var local = email[..at];
        var domain = email[(at + 1)..];
        var visible = local.Length <= 2 ? local[..1] : local[..2];
        return $"{visible}***@{domain}";
    }

    private static ExternalAccessStatusDto MapStatus(PortalExternoAcceso access, int consultas, DateTime? invitacionEnviadaEl = null) => new()
    {
        AccesoID = access.AccesoID,
        Estado = access.Estado,
        CorreoEnmascarado = access.CorreoEnmascarado,
        ExpiraEl = access.ExpiraEl,
        CreadoEl = access.CreadoEl,
        VerificadoEl = access.VerificadoEl,
        UltimoAccesoEl = access.UltimoAccesoEl,
        InvitacionEnviadaEl = invitacionEnviadaEl,
        RevocadoEl = access.RevocadoEl,
        MotivoRevocacion = access.MotivoRevocacion,
        Consultas = consultas,
        TieneCorreo = !string.IsNullOrWhiteSpace(access.CorreoDestino)
    };
}
