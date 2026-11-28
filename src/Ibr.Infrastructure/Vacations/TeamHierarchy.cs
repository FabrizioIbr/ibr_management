using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Jerarquía de un jefe: el mismo CTE recursivo que usa <c>VacationTeamService</c>, extraído para
/// que la matriz, la auditoría y los indicadores resuelvan exactamente el mismo equipo.
/// </summary>
internal static class TeamHierarchy
{
    /// <summary>Ids del árbol completo (subordinados activos, transitivos) más el propio jefe.</summary>
    public static async Task<List<int>> GetEmployeeIdsAsync(IbrDbContext db, int bossEmployeeId, CancellationToken cancellationToken)
    {
        if (bossEmployeeId <= 0) return [];

        var recursive = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true
            ? "WITH RECURSIVE"
            : "WITH";
        // Jefe efectivo: el override interno (BossIDMap) manda sobre el jefe que reporta Buk (BossID).
        // El tope de niveles evita un bucle si un override creara un ciclo en la jerarquía.
        var sql = $"""
            {recursive} Jerarquia AS (
                SELECT EmployeeID, COALESCE(BossIDMap, BossID) AS BossID, 1 AS NivelJerarquico
                FROM Empleados
                WHERE COALESCE(BossIDMap, BossID) = @bossId AND Status = 'activo' AND CompanyID = 2 AND EmployeeID <> @bossId
                UNION ALL
                SELECT e.EmployeeID, COALESCE(e.BossIDMap, e.BossID), j.NivelJerarquico + 1
                FROM Empleados e
                INNER JOIN Jerarquia j ON COALESCE(e.BossIDMap, e.BossID) = j.EmployeeID
                WHERE e.Status = 'activo' AND e.CompanyID = 2 AND j.NivelJerarquico < 50
            )
            SELECT EmployeeID FROM Jerarquia
            """;

        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql;
            var parameter = command.CreateParameter();
            parameter.ParameterName = "bossId";
            parameter.Value = bossEmployeeId;
            command.Parameters.Add(parameter);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var ids = new List<int>();
            while (await reader.ReadAsync(cancellationToken))
            {
                ids.Add(reader.GetInt32(0));
            }

            // El propio jefe también forma parte de su lista (balances, auditoría, planificación y filtros).
            if (!ids.Contains(bossEmployeeId)) ids.Add(bossEmployeeId);
            return ids;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
