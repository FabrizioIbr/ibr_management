namespace Ibr.Application.Mail;

/// <summary>
/// Correo a enviar. <see cref="To"/> exige al menos un destinatario; CC, BCC y adjuntos son
/// opcionales. El cuerpo puede ser texto plano o HTML.
/// </summary>
public sealed record MailRequest(
    IReadOnlyList<string> To,
    string Subject,
    string Body,
    bool IsHtml = true,
    IReadOnlyList<string>? Cc = null,
    IReadOnlyList<string>? Bcc = null,
    IReadOnlyList<MailAttachment>? Attachments = null);

/// <summary>Adjunto en memoria. El nombre es el que verá el destinatario.</summary>
public sealed record MailAttachment(
    string FileName,
    string ContentType,
    byte[] Content,
    string? ContentId = null,
    bool IsInline = false);
