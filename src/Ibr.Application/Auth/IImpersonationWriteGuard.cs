namespace Ibr.Application.Auth;

/// <summary>
/// Autoridad de escritura para acciones ejecutadas desde la UI (Blazor). Bajo suplantación no se
/// permite ninguna mutación, sin excepciones ni flags.
/// </summary>
public interface IImpersonationWriteGuard
{
    Task<bool> CanWriteAsync(CancellationToken cancellationToken = default);

    Task EnsureCanWriteAsync(CancellationToken cancellationToken = default);
}

/// <summary>Se lanza cuando una acción de escritura se intenta bajo suplantación.</summary>
public sealed class ImpersonationWriteDeniedException()
    : InvalidOperationException("Modo lectura: no se permiten cambios durante la suplantación.");
