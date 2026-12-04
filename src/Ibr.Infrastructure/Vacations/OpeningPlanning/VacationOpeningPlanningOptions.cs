namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Fuente de prueba de Fase 7: proyecta el OpeningRun cargado en las tablas Temp como
/// Ledger de solo lectura para el planificador. Deshabilitado por defecto.
/// </summary>
public sealed class VacationOpeningPlanningOptions
{
    public bool Enabled { get; set; }
    public int OpeningRunId { get; set; } = 846;
    public DateOnly CutoffDate { get; set; } = new(2026, 11, 30);
}

/// <summary>Activa la lectura oficial desde el libro de movimientos V2.</summary>
public sealed class VacationLedgerV2Options
{
    public bool OfficialEnabled { get; set; }
}
