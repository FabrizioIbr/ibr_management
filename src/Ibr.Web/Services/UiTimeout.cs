namespace Ibr.Web.Services;

/// <summary>
/// Presupuesto de espera de una pantalla. No reemplaza el CommandTimeout de EF (60 s): es el tope
/// que evita que un bloqueo de la base deje el circuito de Blazor en "cargando" indefinidamente.
/// </summary>
public static class UiTimeout
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);

    /// <summary>Reintentos automáticos antes de dejar que el error llegue a la pantalla.</summary>
    public const int Attempts = 2;

    /// <summary>Cancela la operación a los 10 s y, opcionalmente, cuando se cancela la navegación.</summary>
    public static CancellationTokenSource Create(CancellationToken cancellationToken = default)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(Duration);
        return source;
    }

    /// <summary>
    /// Ejecuta la operación con el presupuesto de la pantalla. Si vence el tiempo (no si el
    /// llamador canceló), reintenta hasta <see cref="Attempts"/> veces antes de propagar el fallo.
    /// </summary>
    public static async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var timeout = Create(cancellationToken);
            try
            {
                return await operation(timeout.Token);
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested && attempt < Attempts)
            {
                // Se agotó el presupuesto de este intento: se reintenta una vez más.
            }
        }
    }
}
