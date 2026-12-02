using System.Net;

namespace Ibr.Application.External.Ceses;

/// <summary>
/// Fuente única del correo de invitación al seguimiento externo.
/// La vista previa y el envío real comparten asunto, contenido y redacción.
/// </summary>
public static class CesesInvitacionEmail
{
    public const string Subject = "Consulta el avance de tu proceso de cese";

    public static string BuildPlainText() =>
        """
        Hola,

        Con el objetivo de mantenerte informado durante tu proceso de desvinculación, hemos habilitado un portal de seguimiento exclusivo para ti.

        Desde este espacio podrás consultar:

        - La situación de tus equipos tecnológicos.
        - El avance de la devolución y recepción de tus equipos.
        - Tu situación administrativa.
        - El estado de tu liquidación y pago.

        Puedes acceder desde tu celular o computadora, sin necesidad de una cuenta corporativa.

        [Consultar mi seguimiento]

        Por tu seguridad, este acceso es personal e intransferible.

        Si tienes alguna consulta, puedes comunicarte con nuestro equipo de Remuneraciones.

        Saludos cordiales,
        Equipo de Remuneraciones
        iBr Perú
        """;

    public static string BuildHtml(string link)
    {
        var safeLink = WebUtility.HtmlEncode(link);
        return $"""
            <p>Hola,</p>
            <p>Con el objetivo de mantenerte informado durante tu proceso de desvinculación, hemos habilitado un portal de seguimiento exclusivo para ti.</p>
            <p>Desde este espacio podrás consultar:</p>
            <ul>
                <li>La situación de tus equipos tecnológicos.</li>
                <li>El avance de la devolución y recepción de tus equipos.</li>
                <li>Tu situación administrativa.</li>
                <li>El estado de tu liquidación y pago.</li>
            </ul>
            <p>Puedes acceder desde tu celular o computadora, sin necesidad de una cuenta corporativa.</p>
            <p style="margin:24px 0;">
                <a href="{safeLink}" style="display:inline-block;padding:12px 20px;border-radius:6px;background:#0F766E;color:#ffffff;text-decoration:none;font-weight:700;">
                    Consultar mi seguimiento
                </a>
            </p>
            <p style="font-size:13px;color:#555555;">Si el botón no funciona, copia y pega este enlace en tu navegador:</p>
            <p style="font-size:13px;word-break:break-all;"><a href="{safeLink}">{safeLink}</a></p>
            <p>Por tu seguridad, este acceso es personal e intransferible.</p>
            <p>Si tienes alguna consulta, puedes comunicarte con nuestro equipo de Remuneraciones.</p>
            <p>Saludos cordiales,<br />Equipo de Remuneraciones<br />iBr Perú</p>
            """;
    }
}
