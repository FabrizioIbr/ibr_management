namespace Ibr.Application.Buk;

/// <summary>Sincroniza periodos y solicitudes de vacaciones desde Buk usando la conexión indicada.</summary>
public interface IVacationSyncService
{
    Task<VacationSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default);
}
