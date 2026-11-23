namespace Ibr.Infrastructure.Persistence;

/// <summary>
/// Ajustes de resiliencia de la conexión a SQL Server. La cadena de conexión (con su servidor y
/// credenciales) sigue viviendo en User Secrets o Key Vault; aquí solo se declaran los parámetros
/// que la aplicación aplica encima de esa cadena, para que no haya que editarla a mano.
/// </summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>
    /// Tope del pool de conexiones. Cuando todos los hilos esperan una conexión libre, las
    /// consultas simples empiezan a encolarse hasta vencer su timeout; 200 deja margen al
    /// planificador y a los circuitos de Blazor.
    /// </summary>
    public int MaxPoolSize { get; set; } = 200;

    /// <summary>
    /// Conexiones que el pool mantiene abiertas desde el arranque. Evita que la primera carga
    /// pague DNS/TLS/login de SQL Server en frío.
    /// </summary>
    public int MinPoolSize { get; set; } = 5;

    /// <summary>
    /// Permite varios lectores simultáneos sobre una misma conexión. Se activa por compatibilidad
    /// con los lotes del cron; el objetivo de fondo es no mantener transacciones largas.
    /// </summary>
    public bool MultipleActiveResultSets { get; set; } = true;

    /// <summary>
    /// Timeout de cada comando. Es una red de seguridad: si una consulta tarda esto, el problema
    /// real es un bloqueo, no la falta de tiempo.
    /// </summary>
    public int CommandTimeoutSeconds { get; set; } = 60;
}
