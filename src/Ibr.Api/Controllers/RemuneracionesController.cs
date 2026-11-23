using Ibr.Application.Auth;
using Ibr.Application.Remuneraciones;
using Ibr.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ibr.Api.Controllers;

/// <summary>
/// Mesa de trabajo de Remuneraciones. Lectura y escritura tienen políticas distintas; el borrado de
/// auditoría exige además el rol más alto. Todo recurso se valida contra IBR Perú (CompanyID = 2):
/// un id inexistente y uno de otra empresa responden exactamente igual (404).
/// </summary>
[ApiController]
[Route("api/remuneraciones")]
public sealed class RemuneracionesController(
    IRemuneracionesWorkbenchService workbench,
    IDbContextFactory<IbrDbContext> dbContextFactory,
    ICurrentUserAccessor currentUser,
    ILogger<RemuneracionesController> logger) : ControllerBase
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

    [HttpGet("empleados/{employeeId:int}/conciliacion")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<ConciliacionEmpleadoDto>> Conciliacion(
        int employeeId,
        CancellationToken cancellationToken)
    {
        if (!await EmployeeInScopeAsync(employeeId, cancellationToken)) return NotFound();

        var result = await workbench.GetConciliacionAsync(employeeId, cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpGet("conciliacion")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<ConciliacionFiltroGlobalDto>> ConciliacionPorFiltro(
        [FromQuery] string concepto,
        [FromQuery] int limite = 200,
        CancellationToken cancellationToken = default) =>
        Ok(await workbench.GetConciliacionPorFiltroAsync(concepto, limite, cancellationToken));

    /// <summary>Auditoría global de solo lectura: todas las filas de Vacaciones_Conciliacion.</summary>
    [HttpGet("auditoria-global")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<IReadOnlyList<AuditoriaGlobalRowDto>>> AuditoriaGlobal(
        CancellationToken cancellationToken) =>
        Ok(await workbench.GetAuditoriaGlobalAsync(cancellationToken));

    /// <summary>Edición en línea de una celda del ledger; deja bitácora de la edición.</summary>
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
                ledgerId, request, cancellationToken, currentUser.UserId));
        }
        catch (InvalidOperationException exception)
        {
            return Problem(title: "No se pudo editar el ledger", detail: exception.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>Sincroniza SOLO los datos de un colaborador (ApiBuk + solicitudes) y lo audita contra C4.</summary>
    [HttpPost("sync-empleado/{employeeId:int}")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<SyncEmpleadoResultDto>> SincronizarEmpleado(
        int employeeId,
        CancellationToken cancellationToken)
    {
        if (!await EmployeeInScopeAsync(employeeId, cancellationToken)) return NotFound();

        try
        {
            return Ok(await workbench.SyncEmployeeAsync(
                employeeId, cancellationToken, currentUser.UserId));
        }
        catch (InvalidOperationException exception)
        {
            return Problem(title: "No se pudo sincronizar al colaborador", detail: exception.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Falló la sincronización del colaborador {EmployeeId} contra Buk.", employeeId);
            return Problem(
                title: "No se pudo sincronizar al colaborador",
                detail: "La sincronización con Buk no se completó. Revisa la conexión e inténtalo de nuevo.",
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>Borra la auditoría del colaborador; exige el rol más alto.</summary>
    [HttpDelete("auditoria/{employeeId:int}")]
    [Authorize(Policy = PortalPolicies.RemuneracionesAdmin)]
    public async Task<ActionResult<DeleteAuditoriaResultDto>> EliminarAuditoria(
        int employeeId,
        CancellationToken cancellationToken)
    {
        if (!await EmployeeInScopeAsync(employeeId, cancellationToken)) return NotFound();

        return Ok(await workbench.DeleteAuditoriaAsync(
            employeeId, cancellationToken, currentUser.UserId));
    }

    /// <summary>Vínculo existente y de IBR Perú. Inexistente o ajeno devuelven lo mismo (false).</summary>
    private async Task<bool> EmployeeInScopeAsync(int employeeId, CancellationToken cancellationToken)
    {
        if (employeeId <= 0) return false;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Employees
            .AsNoTracking()
            .AnyAsync(employee => employee.EmployeeId == employeeId
                && employee.CompanyId == IbrCompanyId, cancellationToken);
    }

    /// <summary>Empleado del ledger si la fila y su vínculo son de IBR Perú; null en cualquier otro caso.</summary>
    private async Task<int?> InScopeEmployeeOfLedgerAsync(int ledgerId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employeeId = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.Id == ledgerId)
            .Select(row => (int?)row.EmployeeId)
            .FirstOrDefaultAsync(cancellationToken);

        if (employeeId is null) return null;

        var inScope = await db.Employees
            .AsNoTracking()
            .AnyAsync(employee => employee.EmployeeId == employeeId && employee.CompanyId == IbrCompanyId, cancellationToken);

        return inScope ? employeeId : null;
    }
}
