namespace Ibr.Application.Integrations;

/// <summary>
/// Nombres de header cuyo valor nunca debe aparecer en un log. El nombre del header de una
/// conexión es dato de BD (<c>AuthHeaderName</c>), así que además de una lista base se reconoce
/// por forma del nombre y se puede registrar cualquiera en caliente.
/// </summary>
public interface ISensitiveHeaders
{
    /// <summary>El pipeline de <c>HttpClient</c> pregunta esto para decidir si redacta el valor.</summary>
    bool IsSensitive(string headerName);

    /// <summary>Marca un header como sensible. Idempotente; ignora nulos y vacíos.</summary>
    void Register(string? headerName);
}
