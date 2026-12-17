namespace Ibr.Application.Vacations.Indicators;

/// <summary>C�mo se calcula la foto. Un mes cerrado solo se reescribe si es expl�cito.</summary>
public enum SnapshotMode
{
    /// <summary>Barrido diario: refresca el mes en curso, nunca toca un mes cerrado.</summary>
    Diario = 0,

    /// <summary>Cierre de mes: escribe y marca la foto como cerrada.</summary>
    Cierre = 1,

    /// <summary>Rec�lculo manual: puede reescribir un mes ya cerrado.</summary>
    Recalculo = 2,

    /// <summary>Compatibilidad hist�rica: capturas intermedias retiradas del calendario.</summary>
    LineaBase = 3,

    /// <summary>Compatibilidad hist�rica: capturas intermedias retiradas del calendario.</summary>
    CierrePlanificacion = 4,

    /// <summary>Compatibilidad hist�rica: capturas intermedias retiradas del calendario.</summary>
    CierreBuk = 5,

    /// <summary>Compatibilidad hist�rica: capturas intermedias retiradas del calendario.</summary>
    Definitiva = 6,

    /// <summary>Apertura de ciclo: congela la necesidad cr�tica de los pr�ximos 3 meses.</summary>
    Apertura = 7,

    /// <summary>Cierre de ciclo: eval�a la obligaci�n congelada contra la cobertura v�lida.</summary>
    CierreCiclo = 8,

    /// <summary>Avance operativo del ciclo abierto: no es una fotograf�a oficial.</summary>
    AvanceCiclo = 9,

    /// <summary>Fotograf�a mensual oficial de seguimiento de un ciclo activo.</summary>
    SeguimientoCiclo = 10
}

/// <summary>Resultado de una captura.</summary>
public sealed record SnapshotResult(
    int Anio,
    int Mes,
    int Empleados,
    int GoceNormal,
    int Omitidos,
    bool Cerrado,
    string? MotivoOmission = null,
    int Insertados = 0,
    int Actualizados = 0,
    int UniversoEvaluado = 0,
    int UniversoIndeterminado = 0,
    int UniversoExcluidoJustificado = 0,
    bool EsProvisional = false);

public sealed record IndicatorOpeningVersionResult(
    short PreviousCaptureVersion,
    short CaptureVersion,
    SnapshotResult Capture);

public interface IIndicatorOpeningVersionService
{
    Task<IndicatorOpeningVersionResult> CaptureNextOpeningVersionAsync(
        int anio,
        int mes,
        short expectedCurrentVersion,
        bool allowOffSchedule,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Captura y persiste el embudo mensual de vacaciones. Es idempotente: la misma foto se puede
/// recalcular y un mes cerrado queda inmutable salvo rec�lculo expl�cito.
/// </summary>
public interface IIndicatorSnapshotService
{
    /// <summary>Calcula y guarda el embudo de un ciclo (reporte).</summary>
    Task<SnapshotResult> CaptureAsync(
        int anio,
        int mes,
        SnapshotMode mode,
        CancellationToken cancellationToken = default,
        DateOnly? captureDate = null,
        bool allowOffSchedule = false,
        DateOnly? photoDate = null,
        DateOnly? scheduledDate = null,
        short? captureVersion = null);

    /// <summary>
    /// Rec�lculo quir�rgico de UN empleado: recomputa y hace upsert de su snapshot de
    /// <paramref name="anio"/>/<paramref name="mes"/> sin tocar a los dem�s empleados y sin
    /// reconciliar planes (quien modific� la planificaci�n ya la guard�).
    /// Por defecto preserva los meses cerrados; solo un rec�lculo hist�rico expl�cito puede
    /// reescribirlos pasando <paramref name="overwriteClosed"/> = true.
    /// Devuelve false si el empleado no aplica (inactivo, fuera de empresa o mes anterior a la serie).
    /// </summary>
    Task<bool> RecalcularEmpleadoAsync(
        int employeeId,
        int anio,
        int mes,
        CancellationToken cancellationToken = default,
        bool overwriteClosed = false);

    /// <summary>Marca como resueltas las excepciones abiertas del colaborador.</summary>
    Task<int> ResolveEmployeeExceptionsAsync(
        int employeeId,
        string resolvedBy,
        CancellationToken cancellationToken = default);

    /// <summary>Recalcula varios meses del mismo empleado compartiendo la carga de datos fuente.</summary>
    Task<IReadOnlyList<bool>> RecalcularEmpleadoMesesAsync(
        int employeeId,
        IReadOnlyList<(int Anio, int Mes)> meses,
        CancellationToken cancellationToken = default,
        bool overwriteClosed = false);

    /// <summary>
    /// Barrido para el cron: refresca el mes en curso y rellena los meses anteriores que quedaron
    /// sin cerrar (por ejemplo si el �ltimo d�a del mes fue feriado o el servidor estaba ca�do).
    /// <paramref name="manual"/> actualiza avances y snapshots operativos V1 sin cerrar
    /// ni alterar una necesidad congelada. Las aperturas las gestiona el job independiente.
    /// </summary>
    Task<IReadOnlyList<SnapshotResult>> CapturePendingAsync(
        CancellationToken cancellationToken = default,
        bool manual = false);

    /// <summary>Apertura mensual y congelamiento de necesidad, independiente del job de seguimiento.</summary>
    Task<IReadOnlyList<SnapshotResult>> CaptureOpeningPendingAsync(
        CancellationToken cancellationToken = default,
        bool manual = false);

    /// <summary>
    /// Lectura de la vista: solo snapshots, sin recalcular en el request del usuario.
    /// Un jefe ve �nicamente su �rbol; Admin y RRHH (<paramref name="unrestricted"/>) ven toda la empresa.
    /// </summary>
    Task<VacationIndicatorsDto> GetAsync(
        IndicatorQuery query,
        int bossEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default,
        bool summaryOnly = false);

    /// <summary>
    /// Proyecci�n ejecutiva del rango: lee todos los snapshots del rango en una sola consulta
    /// y devuelve los totales mensuales, las filas por colaborador y la composici�n del per�odo.
    /// </summary>
    Task<IndicatorProjectionDto> GetProjectionAsync(
        IndicatorRangeQuery query,
        int bossEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default);
}


