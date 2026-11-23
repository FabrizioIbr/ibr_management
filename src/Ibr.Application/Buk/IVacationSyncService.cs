namespace Ibr.Application.Buk;

/// <summary>Sincroniza periodos y solicitudes de vacaciones desde Buk usando la conexión indicada.</summary>
public interface IVacationSyncService
{
    /// <summary>
    /// Pasada general (cron): solicitudes de TODOS los estados (<c>Solicitudes_Vacaciones</c>), el saldo
    /// de <c>vacations_available</c> en <c>Empleados.SaldoActualBuk</c> y, de <c>earned_vacations</c>,
    /// SOLO las truncas actuales (<c>proportional</c>) y las compras sin vencer (<c>compensated</c> con
    /// <c>expiration_date</c> futura o nula) hacia <c>Vacaciones_ApiBuk</c>. Después de ApiBuk refresca
    /// Truncas/Compensadas del periodo actual en <c>Vacaciones_LedgerFinal</c> (C4) y recalcula el Saldo.
    /// Las solicitudes que ya no vienen de Buk se marcan con <c>RequiereAuditoria</c> y
    /// <c>FechaDeteccionAnulacion</c>: fueron eliminadas, no rechazadas.
    /// </summary>
    Task<VacationSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default);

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

    /// <summary>
    /// Sincroniza el catálogo de definiciones de vacaciones (<c>GET vacation_definitions</c>) hacia
    /// <c>Vacaciones_Definitions</c>. Permite interpretar en la UI por qué un periodo no tiene
    /// vencimiento (Días Administrativos) o lo marca Buk como ya vencido (Política Legales vencidas).
    /// </summary>
    /// <returns>Cantidad de definiciones sincronizadas.</returns>
    Task<int> SyncDefinitionsAsync(int connectionId, CancellationToken cancellationToken = default);
}
