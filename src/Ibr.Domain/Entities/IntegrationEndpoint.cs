namespace Ibr.Domain.Entities;

/// <summary>
/// Recurso concreto de una conexión y su programación. <see cref="Code"/> es lo que enlaza
/// la fila con el job en C# (ej. "employees", "vacations").
/// </summary>
public class IntegrationEndpoint
{
    public int EndpointId { get; set; }
    public int ConnectionId { get; set; }

    /// <summary>Código que identifica el job en código. Único dentro de la conexión.</summary>
    public string Code { get; set; } = null!;

    /// <summary>Ruta relativa a <see cref="IntegrationConnection.BaseUrl"/>.</summary>
    public string Path { get; set; } = null!;

    /// <summary>Expresión cron de la programación. <c>null</c> = solo se ejecuta a mano.</summary>
    public string? CronExpression { get; set; }

    /// <summary>Zona horaria con la que se interpreta <see cref="CronExpression"/>.</summary>
    public string TimeZoneId { get; set; } = "America/Lima";

    public bool IsEnabled { get; set; } = true;
    public bool AllowManualRun { get; set; } = true;
    public int PageSize { get; set; } = 100;

    /// <summary>Opciones propias del endpoint, en JSON.</summary>
    public string? SettingsJson { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    public IntegrationConnection Connection { get; set; } = null!;
    public ICollection<IntegrationRun> Runs { get; set; } = new List<IntegrationRun>();
}
