namespace Ibr.Application.External.Ceses;

/// <summary>Parámetros del portal externo de ceses. Se enlazan desde ExternalCeses.</summary>
public sealed class ExternalCesesOptions
{
    public const string SectionName = "ExternalCeses";

    public int SessionMinutes { get; set; } = 30;
    public int OtpMinutes { get; set; } = 5;
    public int OtpMaxAttempts { get; set; } = 5;
    public int OtpResendSeconds { get; set; } = 60;
    public int AccessDays { get; set; } = 7;
}
