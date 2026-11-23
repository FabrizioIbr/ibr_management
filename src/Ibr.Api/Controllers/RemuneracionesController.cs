using Ibr.Application.Remuneraciones;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Ibr.Api.Controllers;

/// <summary>
/// Mesa de trabajo de Remuneraciones. Expone el ledger final, las solicitudes y la conciliación
/// de 5 filtros, además de las acciones puntuales por colaborador. No cambia el esquema.
/// </summary>
[ApiController]
[Authorize]
[Route("api/remuneraciones")]
public sealed class RemuneracionesController(
    IRemuneracionesWorkbenchService workbench,
    ILogger<RemuneracionesController> logger) : ControllerBase
{
    [HttpGet("empleados")]
    public async Task<ActionResult<IReadOnlyList<EmpleadoWorkbenchDto>>> Empleados(
        [FromQuery] string? term,
        CancellationToken cancellationToken) =>
        Ok(await workbench.SearchEmployeesAsync(term ?? string.Empty, cancellationToken));

    [HttpGet("periodos")]
    public async Task<ActionResult<IReadOnlyList<PeriodoWorkbenchDto>>> Periodos(
        CancellationToken cancellationToken) =>
        Ok(await workbench.GetPeriodosAsync(cancellationToken));

    [HttpGet("empleados/{employeeId:int}/detalle")]
    public async Task<ActionResult<EmpleadoWorkbenchDetalleDto>> Detalle(
        int employeeId,
        [FromQuery] string? periodo,
        CancellationToken cancellationToken)
    {
        var detail = await workbench.GetEmpleadoDetalleAsync(employeeId, periodo, cancellationToken);
        return detail is null ? NotFound() : Ok(detail);
    }

    [HttpGet("empleados/{employeeId:int}/conciliacion")]
    public async Task<ActionResult<ConciliacionEmpleadoDto>> Conciliacion(
        int employeeId,
        CancellationToken cancellationToken)
    {
        var result = await workbench.GetConciliacionAsync(employeeId, cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpGet("conciliacion")]
    public async Task<ActionResult<ConciliacionFiltroGlobalDto>> ConciliacionPorFiltro(
        [FromQuery] string concepto,
        [FromQuery] int limite = 200,
        CancellationToken cancellationToken = default) =>
        Ok(await workbench.GetConciliacionPorFiltroAsync(concepto, limite, cancellationToken));

    /// <summary>Auditoría global de solo lectura: todas las filas de Vacaciones_Conciliacion.</summary>
    [HttpGet("auditoria-global")]
    public async Task<ActionResult<IReadOnlyList<AuditoriaGlobalRowDto>>> AuditoriaGlobal(
        CancellationToken cancellationToken) =>
        Ok(await workbench.GetAuditoriaGlobalAsync(cancellationToken));

    /// <summary>Edición en línea de una celda del ledger; deja bitácora de la edición.</summary>
    [HttpPut("ledger/{ledgerId:int}/celda")]
    public async Task<ActionResult<LedgerCellUpdateResultDto>> EditarCelda(
        int ledgerId,
        [FromBody] LedgerCellUpdateRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await workbench.UpdateLedgerCellAsync(ledgerId, request, cancellationToken));
        }
        catch (InvalidOperationException exception)
        {
            return Problem(title: "No se pudo editar el ledger", detail: exception.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>Sincroniza SOLO los datos de un colaborador (ApiBuk + solicitudes) y lo audita contra C4.</summary>
    [HttpPost("sync-empleado/{employeeId:int}")]
    public async Task<ActionResult<SyncEmpleadoResultDto>> SincronizarEmpleado(
        int employeeId,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await workbench.SyncEmployeeAsync(employeeId, cancellationToken));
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

    /// <summary>Borra la auditoría del colaborador; el botón solo se habilita cuando los 5 filtros están en 0.</summary>
    [HttpDelete("auditoria/{employeeId:int}")]
    public async Task<ActionResult<DeleteAuditoriaResultDto>> EliminarAuditoria(
        int employeeId,
        CancellationToken cancellationToken) =>
        Ok(await workbench.DeleteAuditoriaAsync(employeeId, cancellationToken));
}
