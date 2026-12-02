using Ibr.Infrastructure.Persistence;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// RESET 4 CAPAS: <c>Vacaciones_MasterSnapshot</c> y <c>Vacaciones_MasterState</c> fueron eliminadas.
/// El corte del ledger maestro ya no existe; se devuelve <c>null</c> para que los lectores legados
/// (AdminService / TeamService / Indicators) no consulten tablas inexistentes. La conciliación de la
/// Capa 1 (Excel) se recableará sobre <c>Vacaciones_ReporteExcel</c> en fases posteriores.
/// </summary>
internal static class VacationMasterCutoff
{
    public static Task<DateOnly?> GetAsync(IbrDbContext db, CancellationToken cancellationToken = default)
        => Task.FromResult<DateOnly?>(null);
}
