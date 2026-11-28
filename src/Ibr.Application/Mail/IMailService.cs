namespace Ibr.Application.Mail;

/// <summary>
/// Envío de correo con Microsoft Graph usando client credentials (permiso de aplicación, sin
/// usuario interactivo). El token se cachea en memoria y se renueva poco antes de expirar.
/// </summary>
public interface IMailService
{
    /// <summary>
    /// Envía un correo con <c>POST /v1.0/users/{sender}/sendMail</c>. Solo un <c>202 Accepted</c>
    /// se considera éxito; ante otro resultado lanza una excepción tipada.
    /// </summary>
    Task SendAsync(MailRequest request, CancellationToken cancellationToken = default);
}

/// <summary>La configuración de correo está incompleta o es inválida.</summary>
public sealed class MailConfigurationException(string message) : InvalidOperationException(message);

/// <summary>Graph rechazó la autenticación (401): tenant, client id o secreto incorrectos.</summary>
public sealed class MailAuthenticationException(string message) : InvalidOperationException(message);

/// <summary>Graph rechazó o no pudo procesar el envío.</summary>
public sealed class MailDeliveryException(string message, int statusCode) : InvalidOperationException(message)
{
    public int StatusCode { get; } = statusCode;
}
