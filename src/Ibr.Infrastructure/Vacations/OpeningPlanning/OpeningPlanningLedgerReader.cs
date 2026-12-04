using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Lee el OpeningRun cargado en Temp y lo proyecta al Ledger que ya consume el planificador.
/// Es estrictamente de solo lectura y no toca tablas oficiales.
/// </summary>
public sealed class OpeningPlanningLedgerReader(VacationOpeningPlanningOptions options) : IPlanningLedgerReader
{
    public async Task<PlanningLedgerSnapshot> LoadAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        CancellationToken cancellationToken = default)
    {
        if (employeeIds.Count == 0) return PlanningLedgerSnapshot.Empty;

        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return PlanningLedgerSnapshot.Empty;
        var inList = string.Join(", ", ids);

        var hireDates = await db.Employees
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.EmployeeId))
            .Select(employee => new { employee.EmployeeId, employee.HireDate })
            .ToDictionaryAsync(row => row.EmployeeId, row => row.HireDate, cancellationToken);

        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var tempRows = new List<OpeningTempLedgerRow>();
            await using (var command = db.Database.GetDbConnection().CreateCommand())
            {
                command.CommandText =
                    "SELECT TempLedgerID, EmployeeID, Periodo, Ganadas, Tomadas, Compensadas, Truncas, " +
                    "SaldoPendiente, ReservasAprobadas, Confianza, Tipo, Acumuladas " +
                    "FROM dbo.Vacaciones_LedgerFinal_Temp " +
                    $"WHERE OpeningRunId = {options.OpeningRunId} AND EmployeeID IN ({inList});";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    tempRows.Add(new OpeningTempLedgerRow(
                        reader.GetInt32(0),
                        reader.GetInt32(1),
                        reader.GetString(2),
                        reader.GetDecimal(3),
                        reader.GetDecimal(4),
                        reader.GetDecimal(5),
                        reader.GetDecimal(6),
                        reader.GetDecimal(7),
                        reader.GetDecimal(8),
                        reader.IsDBNull(9) ? string.Empty : reader.GetString(9),
                        reader.IsDBNull(10) ? VacationLedgerCategory.Legales : reader.GetString(10),
                        reader.IsDBNull(11) ? 0m : reader.GetDecimal(11)));
                }
            }

            var suspense = new Dictionary<int, decimal>();
            await using (var command = db.Database.GetDbConnection().CreateCommand())
            {
                command.CommandText =
                    "SELECT EmployeeID, SUM(-Dias) AS Suspense " +
                    "FROM dbo.Vacaciones_Movimientos_Temp " +
                    $"WHERE OpeningRunId = {options.OpeningRunId} " +
                    "AND SourceRecordKey = 'Opening:Suspense' " +
                    $"AND EmployeeID IN ({inList}) " +
                    "GROUP BY EmployeeID;";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    suspense[reader.GetInt32(0)] = reader.GetDecimal(1);
            }

            var rows = VacationOpeningLedgerProjection.Map(tempRows, hireDates, suspense, asOf);
            return new PlanningLedgerSnapshot(rows, suspense);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
