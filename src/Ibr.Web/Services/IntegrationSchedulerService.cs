using Cronos;
using Ibr.Application.Integrations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Web.Services;

/// <summary>
/// Planificador de integraciones. Cada minuto revisa los endpoints habilitados con
/// <c>CronExpression</c> y ejecuta los que les toca, interpretando el cron en el
/// <c>TimeZoneId</c> de la fila. No conoce proveedores: Buk, Drive o Gmail se programan igual.
/// Los endpoints sin cron solo se ejecutan a mano.
/// </summary>
internal sealed class IntegrationSchedulerService(
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<IntegrationSchedulerService> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);

    /// <summary>Última ocurrencia ya ejecutada por endpoint, para no repetir dentro del mismo minuto.</summary>
    private readonly Dictionary<int, DateTimeOffset> _lastFired = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Margen para que la app termine de arrancar antes de tocar la BD.
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using var timer = new PeriodicTimer(Tick, clock);
        do
        {
            try
            {
                await RunDueEndpointsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // Un fallo de una corrida no debe matar el planificador.
                logger.LogError(exception, "Error en el ciclo del planificador de integraciones.");
            }
        }
        while (await SafeWaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> SafeWaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task RunDueEndpointsAsync(CancellationToken stoppingToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IbrDbContext>();

        var scheduled = await db.IntegrationEndpoints
            .AsNoTracking()
            .Where(endpoint => endpoint.IsEnabled
                               && endpoint.CronExpression != null
                               && endpoint.Connection.IsEnabled)
            .Select(endpoint => new
            {
                endpoint.EndpointId,
                endpoint.Code,
                endpoint.CronExpression,
                endpoint.TimeZoneId
            })
            .ToListAsync(stoppingToken);

        var now = clock.GetUtcNow();
        foreach (var endpoint in scheduled)
        {
            if (!IsDue(endpoint.EndpointId, endpoint.Code, endpoint.CronExpression!, endpoint.TimeZoneId, now)) continue;

            try
            {
                var runner = scope.ServiceProvider.GetRequiredService<IIntegrationRunner>();
                var summary = await runner.RunAsync(endpoint.EndpointId, IntegrationTrigger.Cron, cancellationToken: stoppingToken);
                logger.LogInformation(
                    "Integración {Code} (endpoint {EndpointId}) terminó en {Status}: {Fetched} leídos, {Inserted} nuevos, {Updated} actualizados.",
                    endpoint.Code, endpoint.EndpointId, summary.Status, summary.Counts.Fetched, summary.Counts.Inserted, summary.Counts.Updated);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // El runner ya dejó la corrida en Failed con su mensaje en IntegrationRuns.
                logger.LogError(exception, "La integración {Code} (endpoint {EndpointId}) falló.", endpoint.Code, endpoint.EndpointId);
            }
        }
    }

    /// <summary>
    /// Toca ejecutar si la ocurrencia anterior del cron cae dentro del último ciclo y no se
    /// ejecutó ya. En el primer ciclo solo se registra la referencia, para no disparar al arrancar.
    /// </summary>
    private bool IsDue(int endpointId, string code, string cron, string timeZoneId, DateTimeOffset now)
    {
        CronExpression expression;
        TimeZoneInfo zone;
        try
        {
            // Cronos distingue 5 campos (minutos) de 6 (con segundos).
            expression = CronExpression.Parse(cron.Trim(), cron.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 5
                ? CronFormat.IncludeSeconds
                : CronFormat.Standard);
            zone = ResolveZone(timeZoneId);
        }
        catch (Exception exception) when (exception is CronFormatException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            logger.LogWarning(
                "El endpoint {Code} ({EndpointId}) tiene cron «{Cron}» o zona «{Zone}» inválidos: se omite.",
                code, endpointId, cron, timeZoneId);
            return false;
        }

        if (!_lastFired.TryGetValue(endpointId, out var reference))
        {
            _lastFired[endpointId] = now;
            return false;
        }

        var next = expression.GetNextOccurrence(reference, zone, inclusive: false);
        if (next is null || next > now) return false;

        _lastFired[endpointId] = next.Value;
        return true;
    }

    private static TimeZoneInfo ResolveZone(string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException) when (timeZoneId == "America/Lima")
        {
            // Windows sin ICU no conoce los ids IANA.
            return TimeZoneInfo.FindSystemTimeZoneById("SA Pacific Standard Time");
        }
    }
}
