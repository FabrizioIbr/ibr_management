namespace Ibr.Application.Buk;

/// <summary>Sincroniza las empresas de Buk hacia la tabla local <c>Companies</c> usando la conexión indicada.</summary>
public interface ICompanySyncService
{
    /// <param name="connectionId">Conexión de Buk que se usa para esta sincronización.</param>
    Task<CompanySyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default);
}
