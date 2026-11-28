namespace Ibr.Application.Auth;

/// <summary>
/// Valida la URL de retorno para evitar open redirects. Se comparte entre el controlador OIDC
/// (<c>Ibr.Api</c>) y el Login (<c>Ibr.Web</c>). No sustituye a <c>Url.IsLocalUrl</c>: ambos
/// gates se aplican en el controlador.
/// </summary>
public static class ReturnUrlSanitizer
{
    public const string Default = "/dashboard";

    public static string Local(string? candidate) => IsLocal(candidate) ? candidate! : Default;

    internal static bool IsLocal(string? url)
    {
        if (!IsLocalCore(url))
        {
            return false;
        }

        // Defensa contra doble codificación: "%252f%252f..." debe rechazarse igual que "//...".
        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(url!);
        }
        catch (UriFormatException)
        {
            return false;
        }

        return decoded == url || IsLocalCore(decoded);
    }

    private static bool IsLocalCore(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url[0] != '/')
        {
            return false;
        }

        // "/" es local; "//host" y "/\host" no lo son.
        if (url.Length == 1)
        {
            return true;
        }

        if (url[1] is '/' or '\\')
        {
            return false;
        }

        // Variantes codificadas que el navegador puede normalizar a "//".
        return !url.StartsWith("/%2f", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("/%5c", StringComparison.OrdinalIgnoreCase);
    }
}
