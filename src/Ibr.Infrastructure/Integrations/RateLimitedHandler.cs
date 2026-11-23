using System.Net;
using System.Threading;
using System.Threading.RateLimiting;

namespace Ibr.Infrastructure.Integrations;

/// <summary>
/// Rate limiter del pipeline de integraciones: un token bucket compartido admite N peticiones
/// por segundo; el excedente hace cola (no duerme por llamada) y, si la cola se desborda,
/// responde 429 localmente para que la capa de resiliencia reintente con backoff.
/// </summary>
internal sealed class RateLimitedHandler(RateLimiter limiter) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var lease = await limiter.AcquireAsync(1, cancellationToken).ConfigureAwait(false);
        if (!lease.IsAcquired)
        {
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                ReasonPhrase = "Rate limit local: cola del limitador saturada",
                RequestMessage = request,
            };
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
