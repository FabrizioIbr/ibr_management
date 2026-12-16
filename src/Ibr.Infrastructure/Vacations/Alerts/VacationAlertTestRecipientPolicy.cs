using System.Net.Mail;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>
/// Regla única del destinatario de prueba: formato válido, dominio autorizado y asunto marcado
/// como PRUEBA. La comparten el simulador y el orquestador de alertas.
/// </summary>
internal static class VacationAlertTestRecipientPolicy
{
    public const string TestPrefix = "[SIMULACIÓN] ";

    public static string? Normalize(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return null;
        return MailAddress.TryCreate(trimmed, out var address) ? address.Address : null;
    }

    public static bool IsAuthorized(
        string email,
        IReadOnlyList<string> configuredDomains,
        out string? error)
    {
        var domains = configuredDomains
            .Where(domain => !string.IsNullOrWhiteSpace(domain))
            .Select(domain => domain.Trim().TrimStart('@'))
            .ToArray();
        if (domains.Length == 0)
        {
            error = "No hay dominios autorizados configurados para el envío de prueba.";
            return false;
        }

        var at = email.LastIndexOf('@');
        if (at < 0 || at == email.Length - 1)
        {
            error = "El destinatario de prueba no tiene un correo válido.";
            return false;
        }

        var domain = email[(at + 1)..];
        if (domains.Contains(domain, StringComparer.OrdinalIgnoreCase))
        {
            error = null;
            return true;
        }

        error = $"El destinatario de prueba debe pertenecer a un dominio autorizado ({string.Join(", ", domains)}).";
        return false;
    }

    public static string MarkAsTest(string subject) =>
        subject.StartsWith(TestPrefix, StringComparison.OrdinalIgnoreCase)
            ? subject
            : TestPrefix + subject;
}
