using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>Locks the policy key and every persisted source used by eligibility diagnostics.</summary>
internal static class VacationFractionationConcurrencyLocks
{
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
            SELECT EmployeeID FROM dbo.Empleados WITH (UPDLOCK, HOLDLOCK) WHERE EmployeeID = {employeeId};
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
