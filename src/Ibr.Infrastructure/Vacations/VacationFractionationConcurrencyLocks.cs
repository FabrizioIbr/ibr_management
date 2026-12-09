using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ibr.Infrastructure.Vacations;

/// <summary>Locks the policy key and every persisted source used by eligibility diagnostics.</summary>
internal static class VacationFractionationConcurrencyLocks
{
    public static async Task LockForPlanWriteAsync(
        IbrDbContext db,
        int employeeId,
        IReadOnlyCollection<Ibr.Application.Vacations.VacationPlanningAllocationLeg> legs,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsSqlServer()) return;
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("La validación de disponibilidad requiere una transacción activa.");
        var resources = legs
            .Select(leg => $"VacationClose:{employeeId}:{leg.VinculoLaboralId.Trim()}:{leg.EarningPeriodId.Trim()}")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(resource => resource, StringComparer.OrdinalIgnoreCase);
        var connection = db.Database.GetDbConnection();
        foreach (var resource in resources)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DECLARE @resultado INT; EXEC @resultado = sp_getapplock @Resource=@recurso, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=60000; SELECT @resultado;";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@recurso";
            parameter.Value = resource;
            command.Parameters.Add(parameter);
            var result = await command.ExecuteScalarAsync(cancellationToken);
            if (result is null || result == DBNull.Value || Convert.ToInt32(result) < 0)
                throw new InvalidOperationException("La disponibilidad cambió y no se pudo bloquear para revalidarla. Actualiza la disponibilidad e inténtalo nuevamente.");
        }
    }

    public static async Task LockForEligibilityAsync(
        IbrDbContext db,
        int employeeId,
        string vinculo,
        string earning,
        DateOnly asOf,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsSqlServer()) return;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT EmployeeID
            FROM dbo.Vacaciones_Fraccionamiento_Politica WITH (UPDLOCK, HOLDLOCK)
            WHERE EmployeeID = {employeeId}
              AND VinculoLaboralId = {vinculo}
              AND EarningPeriodId = {earning};
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT EmployeeID FROM dbo.EmpleadoPeriodos WITH (UPDLOCK, HOLDLOCK) WHERE EmployeeID = {employeeId};
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT EmployeeID FROM dbo.Vacaciones_LedgerFinal WITH (UPDLOCK, HOLDLOCK) WHERE EmployeeID = {employeeId};
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT EmployeeID FROM dbo.Vacaciones_Movimientos WITH (UPDLOCK, HOLDLOCK) WHERE EmployeeID = {employeeId};
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT assignment.AsignacionID
            FROM dbo.Solicitud_Asignaciones AS assignment WITH (UPDLOCK, HOLDLOCK)
            INNER JOIN dbo.Vacaciones_Movimientos AS movement WITH (UPDLOCK, HOLDLOCK)
                ON movement.MovimientoID = assignment.MovimientoID
            WHERE movement.EmployeeID = {employeeId};
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT EmployeeID FROM dbo.Solicitudes_Vacaciones WITH (UPDLOCK, HOLDLOCK) WHERE EmployeeID = {employeeId};
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT EmployeeID FROM dbo.Planificacion_Vacaciones WITH (UPDLOCK, HOLDLOCK) WHERE EmployeeID = {employeeId};
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT EmployeeID FROM dbo.Acuerdos_Compra WITH (UPDLOCK, HOLDLOCK) WHERE EmployeeID = {employeeId};
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT EmployeeID FROM dbo.Vacaciones_Fraccionamiento_Atribucion WITH (UPDLOCK, HOLDLOCK)
            WHERE EmployeeID = {employeeId};
            """, cancellationToken);

        var monthStart = new DateOnly(asOf.Year, asOf.Month, 1);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT PoliticaID FROM dbo.Indicadores_PoliticaVencidos WITH (UPDLOCK, HOLDLOCK)
            WHERE VigenteDesde <= {monthStart};
            """, cancellationToken);
    }

    public static async Task<VacationExpiredPolicy> GetExpiredPolicyAsync(
        IbrDbContext db,
        DateOnly asOf,
        CancellationToken cancellationToken)
    {
        var monthStart = new DateOnly(asOf.Year, asOf.Month, 1);
        var policy = await db.IndicatorPolicies.AsNoTracking()
            .Where(row => row.EffectiveFrom <= monthStart)
            .OrderByDescending(row => row.EffectiveFrom)
            .FirstOrDefaultAsync(cancellationToken);
        return string.Equals(policy?.Policy, IndicatorPolicyCode.Freeze, StringComparison.OrdinalIgnoreCase)
            ? VacationExpiredPolicy.Freeze
            : VacationExpiredPolicy.Carry;
    }
}
