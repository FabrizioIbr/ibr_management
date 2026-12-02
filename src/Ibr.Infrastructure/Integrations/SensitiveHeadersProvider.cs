using System.Collections.Concurrent;
using Ibr.Application.Integrations;

namespace Ibr.Infrastructure.Integrations;

/// <summary>
/// Singleton que decide qué headers se redactan en los logs de <c>HttpClient</c>.
/// Por defecto el pipeline de <c>IHttpClientFactory</c> escribe todos los headers en nivel
/// <c>Trace</c> sin redactar nada: esto es lo que evita que un token acabe en un log.
/// <para>
/// Sin candados: <see cref="Defaults"/> y <see cref="SensitiveFragments"/> son inmutables y lo
/// único que muta es un <see cref="ConcurrentDictionary{TKey,TValue}"/>. <see cref="IsSensitive"/>
/// está en el camino caliente (una pregunta por header de cada request) y no debe contender con
/// <see cref="Register"/>, que llegan a la vez desde el guardado de conexiones y desde la fábrica.
/// </para>
/// </summary>
internal sealed class SensitiveHeadersProvider : ISensitiveHeaders
{
    /// <summary>Headers de credencial habituales, independientes de lo que haya en la BD. Nunca se muta.</summary>
    private static readonly HashSet<string> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "WWW-Authenticate",
        "auth_token", "Cookie", "Set-Cookie",
        "X-Api-Key", "Api-Key", "X-Auth-Token", "X-Access-Token"
    };

    /// <summary>
    /// Un nombre que contenga cualquiera de estos fragmentos se trata como credencial.
    /// Cubre los headers propios de proveedores futuros sin tener que registrarlos.
    /// </summary>
    private static readonly string[] SensitiveFragments =
    [
        "token", "auth", "key", "secret", "password", "cookie", "credential"
    ];

    /// <summary>Headers registrados en caliente (el <c>AuthHeaderName</c> de cada conexión).</summary>
    private readonly ConcurrentDictionary<string, byte> _registered = new(StringComparer.OrdinalIgnoreCase);

    public bool IsSensitive(string headerName)
    {
        if (string.IsNullOrWhiteSpace(headerName)) return false;

        var name = headerName.Trim();
        return Defaults.Contains(name) || _registered.ContainsKey(name) || PatternMatch(name);
    }

    public void Register(string? headerName)
    {
        if (string.IsNullOrWhiteSpace(headerName)) return;

        _registered.TryAdd(headerName.Trim(), 0);
    }

    private static bool PatternMatch(string name) =>
        SensitiveFragments.Any(fragment => name.Contains(fragment, StringComparison.OrdinalIgnoreCase));
}
