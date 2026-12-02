namespace Ibr.Application.External;

/// <summary>
/// URL base pública compartida por los portales externos de iBr Management.
/// Cada portal conserva sus propias rutas y reutiliza esta base.
/// </summary>
public sealed class PublicPortalOptions
{
    public string BaseUrl { get; set; } = string.Empty;
}
