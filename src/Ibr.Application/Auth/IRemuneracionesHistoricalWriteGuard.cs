namespace Ibr.Application.Auth;

/// <summary>Autoriza operaciones que pueden corregir derechos históricos de vacaciones.</summary>
public interface IRemuneracionesHistoricalWriteGuard
{
    Task EnsureCanWriteAsync(CancellationToken cancellationToken = default);
}
