using System.Net;
using Microsoft.AspNetCore.Http;

namespace Ibr.Web.Auth;

/// <summary>
/// Resuelve el origen (esquema + host) que ve el navegador. La idea es que una sesión abierta por
/// <c>localhost</c> se quede en <c>localhost</c> y una abierta por el túnel se quede en el túnel,
/// sin que una redirección salte de un host al otro.
/// </summary>
public static class RequestOrigin
{
    /// <summary>¿La petición llegó por loopback (<c>localhost</c>, <c>127.0.0.1</c>, <c>::1</c>)?</summary>
    public static bool IsLoopback(HttpRequest request) => IsLoopbackHost(request.Host);

    public static bool IsLoopbackHost(HostString host)
    {
        if (string.IsNullOrEmpty(host.Host)) return true;

        if (host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;

        return IPAddress.TryParse(host.Host.TrimStart('[').TrimEnd(']'), out var address)
               && IPAddress.IsLoopback(address);
    }

    /// <summary>
    /// Origen efectivo. <paramref name="publicOrigin"/> solo se usa como respaldo cuando el proxy
    /// no reenvió el host (la petición parece local) y la petición no vino realmente de loopback.
    /// Si el host ya es el del túnel, ese manda: un túnel nuevo no queda atado a un valor viejo.
    /// </summary>
    public static string Resolve(HttpRequest request, string? publicOrigin)
    {
        if (IsLoopback(request)) return Current(request);
        if (!IsLoopbackHost(request.Host)) return Current(request);

        return TryParseOrigin(publicOrigin, out var origin) ? origin : Current(request);
    }

    /// <summary>Origen de la petición tal como quedó después de <c>UseForwardedHeaders</c>.</summary>
    public static string Current(HttpRequest request) => $"{request.Scheme}://{request.Host.Value}";

    public static bool TryParseOrigin(string? value, out string origin)
    {
        origin = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme is not ("http" or "https")) return false;

        origin = $"{uri.Scheme}://{uri.Authority}";
        return true;
    }

    /// <summary>¿Es un <c>Location</c> absoluto que apunta a loopback (la fuga que rompe el túnel)?</summary>
    public static bool IsAbsoluteLoopback(string? location, out Uri target)
    {
        target = null!;
        if (string.IsNullOrWhiteSpace(location)) return false;
        if (!Uri.TryCreate(location, UriKind.Absolute, out var candidate)) return false;
        if (candidate.Scheme is not ("http" or "https")) return false;
        if (!IsLoopbackHost(new HostString(candidate.Host))) return false;

        target = candidate;
        return true;
    }

    /// <summary>Conserva ruta, query y fragmento de <paramref name="target"/>, pero cambia el origen.</summary>
    public static string Rebase(Uri target, string origin) =>
        $"{origin.TrimEnd('/')}{target.PathAndQuery}{target.Fragment}";
}
