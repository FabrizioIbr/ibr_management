namespace Ibr.Application.Buk;

/// <summary>Sincroniza periodos y solicitudes de vacaciones desde Buk usando la conexión indicada.</summary>
public interface IVacationSyncService
{
    /// <summary>
    /// Pasada general (cron): refresca el periodo trunco actual (<c>proportional</c>) en
    /// <c>Vacaciones_ApiBuk</c> y en el ledger vigente (C4). Sincroniza las solicitudes de Buk
    /// considerando como relevantes las de <c>RequestedAt</c> de los últimos meses, sin limitar
    /// el goce futuro, y conserva el seguimiento de las locales pendientes, en auditoría o con
    /// goce futuro. Procesa todos los estados para reflejar aprobaciones, rechazos y
    /// cancelaciones. Nunca toca periodos históricos: se ignora todo lo anterior a la
    /// <c>FechaCorte</c> del último lote de importación publicado.
    /// </summary>
    Task<VacationSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default);

    Task<VacationSyncResult> SyncWithRunAsync(int connectionId, int? integrationRunId, CancellationToken cancellationToken = default) =>
        SyncAsync(connectionId, cancellationToken);

    /// <summary>
    /// Escaneo manual de UN solo colaborador (vista Remuneraciones): a diferencia del cron, extrae
    /// TODO el historial de <c>earned_vacations</c> —proporcional, compensado o antiguo— hacia
    /// <c>Vacaciones_ApiBuk</c> para poder conciliar contra la tabla final; refresca el saldo
    /// (<c>vacations_available</c>) y sus solicitudes, y también actualiza Truncas/Compensadas/Saldo
    /// en C4.
    /// </summary>
    /// <param name="connectionId">Conexión de Buk que se usa.</param>
    /// <param name="employeeId">Id de Buk del colaborador (coincide con <c>Employee.EmployeeId</c> local).</param>
    Task<VacationSyncResult> SyncEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken = default);

    Task<VacationSyncResult> SyncEmployeeWithRunAsync(int connectionId, int employeeId, int? integrationRunId, CancellationToken cancellationToken = default) =>
        SyncEmployeeAsync(connectionId, employeeId, cancellationToken);

    /// <summary>
    /// Sincroniza el catálogo de definiciones de vacaciones (<c>GET vacation_definitions</c>) hacia
    /// <c>Vacaciones_Definitions</c>. Permite interpretar en la UI por qué un periodo no tiene
    /// vencimiento (Días Administrativos) o lo marca Buk como ya vencido (Política Legales vencidas).
    /// </summary>
    /// <returns>Cantidad de definiciones sincronizadas.</returns>
    Task<int> SyncDefinitionsAsync(int connectionId, CancellationToken cancellationToken = default);
}
