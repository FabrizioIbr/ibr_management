using Ibr.Application.Auth;
using Ibr.Application.Mail;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Ibr.Api.Controllers;

/// <summary>
/// Prueba de envío de correo. Solo administradores (Gestión Maestros + System_Admin). No expone
/// credenciales ni tokens: todo el envío lo resuelve <see cref="IMailService"/>.
/// </summary>
[ApiController]
[Authorize(Policy = PortalPolicies.IntegrationsAdmin)]
[Route("api/mail")]
public sealed class MailController(IMailService mail, ILogger<MailController> logger) : ControllerBase
{
    /// <summary>Envía un correo de prueba a la dirección indicada.</summary>
    [HttpPost("test")]
    public async Task<IActionResult> SendTest(MailTestRequest request, CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.To))
        {
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]>
            {
                ["to"] = ["Indica la dirección de destino del correo de prueba."]
            }));
        }

        try
        {
            await mail.SendAsync(
                new MailRequest(
                    [request.To.Trim()],
                    "Prueba de correo — Portal IBR",
                    BuildTestBody(request.To.Trim()),
                    IsHtml: true),
                cancellationToken);

            return Accepted(new { status = "accepted", to = request.To.Trim() });
        }
        catch (MailConfigurationException exception)
        {
            logger.LogError(exception, "Configuración de correo incompleta al probar el envío.");
            return Problem(
                title: "Configuración de correo incompleta",
                detail: exception.Message,
                statusCode: StatusCodes.Status500InternalServerError);
        }
        catch (MailAuthenticationException exception)
        {
            logger.LogError(exception, "Microsoft Graph rechazó la autenticación al probar el correo.");
            return Problem(
                title: "No se pudo autenticar con Microsoft Graph",
                detail: exception.Message,
                statusCode: StatusCodes.Status502BadGateway);
        }
        catch (MailDeliveryException exception)
        {
            logger.LogError(exception, "Microsoft Graph rechazó el correo de prueba. HTTP {Status}.", exception.StatusCode);
            return Problem(
                title: "Microsoft Graph rechazó el envío",
                detail: exception.Message,
                statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private static string BuildTestBody(string recipient) =>
        $"""
        <!DOCTYPE html>
        <html lang="es">
        <body style="font-family: Segoe UI, Arial, sans-serif; color: #1f2937;">
          <h2 style="color: #0f4c81;">Portal IBR — Correo de prueba</h2>
          <p>Este mensaje confirma que el envío automático con Microsoft Graph está configurado correctamente.</p>
          <p><strong>Destinatario:</strong> {System.Net.WebUtility.HtmlEncode(recipient)}</p>
          <p style="color: #6b7280; font-size: 12px;">Correo generado automáticamente. No respondas a este mensaje.</p>
        </body>
        </html>
        """;
}
