using Ibr.Application.Auth;
using Ibr.Application.Remuneraciones;
using Ibr.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Api.Controllers;

/// <summary>
/// Mesa de trabajo de Remuneraciones. Lectura y escritura tienen politicas distintas; todo recurso
/// se valida contra IBR Peru (CompanyID = 2): un id inexistente y uno de otra empresa responden
/// exactamente igual (404).
/// </summary>
[ApiController]
[Route("api/remuneraciones")]
public sealed class RemuneracionesController(
    IRemuneracionesWorkbenchService workbench,
    IDbContextFactory<IbrDbContext> dbContextFactory) : ControllerBase
{
    private const int IbrCompanyId = 2;

    [HttpGet("empleados")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<IReadOnlyList<EmpleadoWorkbenchDto>>> Empleados(
        [FromQuery] string? term,
        CancellationToken cancellationToken) =>
        Ok(await workbench.SearchEmployeesAsync(term ?? string.Empty, cancellationToken));

    [HttpGet("periodos")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<IReadOnlyList<PeriodoWorkbenchDto>>> Periodos(
        CancellationToken cancellationToken) =>
        Ok(await workbench.GetPeriodosAsync(cancellationToken));

    [HttpGet("empleados/{employeeId:int}/detalle")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<EmpleadoWorkbenchDetalleDto>> Detalle(
        int employeeId,
        [FromQuery] string? periodo,
        CancellationToken cancellationToken)
    {
        if (!await EmployeeInScopeAsync(employeeId, cancellationToken)) return NotFound();

        var detail = await workbench.GetEmpleadoDetalleAsync(employeeId, periodo, cancellationToken);
        return detail is null ? NotFound() : Ok(detail);
    }

    /// <summary>Edicion en linea de una celda del ledger; deja bitacora en el log estructurado.</summary>
    [HttpPut("ledger/{ledgerId:int}/celda")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<LedgerCellUpdateResultDto>> EditarCelda(
        int ledgerId,
        [FromBody] LedgerCellUpdateRequest request,
        CancellationToken cancellationToken)
    {
        if (await InScopeEmployeeOfLedgerAsync(ledgerId, cancellationToken) is null) return NotFound();

        try
        {
            return Ok(await workbench.UpdateLedgerCellAsync(
                ledgerId, request, cancellationToken, User.GetUserId()));
        }
        catch (InvalidOperationException exception)
        {
            return Problem(title: "No se pudo editar el ledger", detail: exception.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>Vinculo existente y de IBR Peru. Inexistente o ajeno devuelven lo mismo (false).</summary>
    private async Task<bool> EmployeeInScopeAsync(int employeeId, CancellationToken cancellationToken)
    {
        if (employeeId <= 0) return false;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Employees
            .AsNoTracking()
            .AnyAsync(employee => employee.EmployeeId == employeeId
                && employee.CompanyId == IbrCompanyId, cancellationToken);
    }

    /// <summary>Empleado del ledger si la fila y su vinculo son de IBR Peru; null en cualquier otro caso.</summary>
    private async Task<int?> InScopeEmployeeOfLedgerAsync(int ledgerId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employeeId = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.Id == ledgerId && row.IsCurrent)
            .Select(row => (int?)row.EmployeeId)
            .FirstOrDefaultAsync(cancellationToken);

        if (employeeId is null) return null;

        var inScope = await db.Employees
            .AsNoTracking()
            .AnyAsync(employee => employee.EmployeeId == employeeId && employee.CompanyId == IbrCompanyId, cancellationToken);

        return inScope ? employeeId : null;
    }
}
