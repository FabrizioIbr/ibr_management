using Ibr.Application.Ceses;
using Ibr.Application.External;
using Ibr.Application.External.Ceses;
using Ibr.Application.Zoho;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Ceses;

internal sealed class CesesConfiguracionService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IOptions<ZohoOptions> zohoOptions,
    IOptions<CesesAutoSyncOptions> syncOptions,
    IOptions<CesesNotificacionesOptions> notificationOptions,
    IOptions<ExternalCesesOptions> externalOptions,
    IOptions<PublicPortalOptions> publicPortalOptions) : ICesesConfiguracionService
{
    public async Task<CesesConfiguracionDto> GetAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var lastLog = await db.ZohoSyncLogs.AsNoTracking()
            .OrderByDescending(item => item.IniciadoEl)
            .FirstOrDefaultAsync(cancellationToken);
        var sync = syncOptions.Value;
        var notifications = notificationOptions.Value;
        var external = externalOptions.Value;
        var publicPortal = publicPortalOptions.Value;
        var zoho = zohoOptions.Value;

        return new CesesConfiguracionDto
        {
            Sync = new CesesSyncConfigDto
            {
                ZohoConfigurado = zoho.IsConfigured,
                TareaHabilitada = sync.Enabled,
                Cron = sync.Cron,
                TimeZoneId = sync.TimeZoneId,
                BatchSize = sync.BatchSize,
                MaxParallelism = sync.MaxParallelism,
                UltimaEjecucion = lastLog?.FinalizadoEl ?? lastLog?.IniciadoEl,
                UltimoResultado = lastLog?.Exito switch { true => "Correcto", false => "Con error", null => "En curso" },
                ProcesadosUltimaCorrida = lastLog?.Leidos ?? 0,
                ExitososUltimaCorrida = (lastLog?.Insertados ?? 0) + (lastLog?.Actualizados ?? 0),
                FallidosUltimaCorrida = lastLog?.Exito == false ? 1 : 0,
                NotificacionesAutomaticasHabilitadas = notifications.EnvioAutomaticoHabilitado
            },
            Notifications =
            [
                new() { Evento = "Equipos en traslado", Habilitado = notifications.EnvioAutomaticoHabilitado && notifications.NotificarTraslado, Plantilla = "Te informamos que tus equipos se encuentran en traslado. Puedes consultar las novedades mediante el portal de seguimiento." },
                new() { Evento = "Equipos recibidos", Habilitado = notifications.EnvioAutomaticoHabilitado && notifications.NotificarRecepcion, Plantilla = "Se ha registrado la recepción de tus equipos. Consulta el portal para conocer el avance." },
                new() { Evento = "Liberación administrativa", Habilitado = notifications.EnvioAutomaticoHabilitado && notifications.NotificarLiberacion, Plantilla = "Se ha registrado una actualización en tu situación administrativa. Consulta el portal para conocer el estado de tu proceso." },
                new() { Evento = "Pago registrado", Habilitado = notifications.EnvioAutomaticoHabilitado && notifications.NotificarPago, Plantilla = "Se ha registrado información sobre el pago de tu liquidación. Consulta el portal para conocer los detalles disponibles." }
            ],
            External = new CesesExternalConfigDto
            {
                VigenciaEnlaceDias = external.AccessDays,
                VigenciaOtpMinutos = external.OtpMinutes,
                MaxIntentosOtp = external.OtpMaxAttempts,
                ReenvioOtpSegundos = external.OtpResendSeconds,
                DuracionSesionMinutos = external.SessionMinutes,
                PublicBaseUrl = publicPortal.BaseUrl,
                ServicioPublicoConfigurado = !string.IsNullOrWhiteSpace(publicPortal.BaseUrl)
            },
            Messages = BuildMessages()
        };
    }

    private static IReadOnlyList<CesesPublicMessageDto> BuildMessages()
    {
        var items = SolicitudEstadoCatalogo.All
            .Select(state => new CesesPublicMessageDto
            {
                Estado = state,
                Mensaje = SolicitudEstadoCatalogo.MensajePublico(state)
            }).ToList();
        items.Add(new CesesPublicMessageDto { Estado = "Activos pendientes", Mensaje = CeseSeguimientoPublicoCatalogo.ActivosPendientes });
        items.Add(new CesesPublicMessageDto { Estado = "Devolución en proceso", Mensaje = CeseSeguimientoPublicoCatalogo.EnDevolucion });
        items.Add(new CesesPublicMessageDto { Estado = "Sin activos confirmados", Mensaje = CeseSeguimientoPublicoCatalogo.SinActivos });
        items.Add(new CesesPublicMessageDto { Estado = "Liberación registrada", Mensaje = CeseSeguimientoPublicoCatalogo.Liberado });
        items.Add(new CesesPublicMessageDto { Estado = "Información insuficiente", Mensaje = CeseSeguimientoPublicoCatalogo.Verificando });
        return items;
    }
}
