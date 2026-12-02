namespace Ibr.Application.Vacations.Indicators;

/// <summary>Cómo se calcula la foto. Un mes cerrado solo se reescribe si es explícito.</summary>
public enum SnapshotMode
{
    /// <summary>Barrido diario: refresca el mes en curso, nunca toca un mes cerrado.</summary>
    Diario = 0,

    /// <summary>Cierre de mes: escribe y marca la foto como cerrada.</summary>
    Cierre = 1,

    /// <summary>Recálculo manual: puede reescribir un mes ya cerrado.</summary>
    Recalculo = 2
}

/// <summary>Resultado de una captura.</summary>
public sealed record SnapshotResult(
    int Anio,
    int Mes,
    int Empleados,
    int GoceNormal,
    int Omitidos,
    bool Cerrado);

/// <summary>
/// Captura y persiste el embudo mensual de vacaciones. Es idempotente: la misma foto se puede
/// recalcular y un mes cerrado queda inmutable salvo recálculo explícito.
/// </summary>
public interface IIndicatorSnapshotService
{
    /// <summary>Calcula y guarda el embudo de un mes (reporte).</summary>
    Task<SnapshotResult> CaptureAsync(int anio, int mes, SnapshotMode mode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Recálculo quirúrgico de UN empleado: recomputa y hace upsert de su snapshot de
    /// <paramref name="anio"/>/<paramref name="mes"/> sin tocar a los demás empleados y sin
    /// reconciliar planes (quien modificó la planificación ya la guardó).
    /// Por defecto preserva los meses cerrados; solo un recálculo histórico explícito puede
    /// reescribirlos pasando <paramref name="overwriteClosed"/> = true.
    /// Devuelve false si el empleado no aplica (inactivo, fuera de empresa o mes anterior a la serie).
    /// </summary>
    Task<bool> RecalcularEmpleadoAsync(
        int employeeId,
        int anio,
        int mes,
        CancellationToken cancellationToken = default,
        bool overwriteClosed = false);

    /// <summary>
    /// Barrido para el cron: refresca el mes en curso y rellena los meses anteriores que quedaron
    /// sin cerrar (por ejemplo si el último día del mes fue feriado o el servidor estaba caído).
    /// </summary>
    Task<IReadOnlyList<SnapshotResult>> CapturePendingAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Lectura de la vista: solo snapshots, sin recalcular en el request del usuario.
    /// Un jefe ve únicamente su árbol; Admin y RRHH (<paramref name="unrestricted"/>) ven toda la empresa.
    /// </summary>
    Task<VacationIndicatorsDto> GetAsync(
        IndicatorQuery query,
        int bossEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Proyección ejecutiva del rango: lee todos los snapshots del rango en una sola consulta
    /// y devuelve los totales mensuales, las filas por colaborador y la composición del período.
    /// </summary>
    Task<IndicatorProjectionDto> GetProjectionAsync(
        IndicatorRangeQuery query,
        int bossEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default);
}
