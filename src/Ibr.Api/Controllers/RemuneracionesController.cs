using Ibr.Application.Auth;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Time;
using Ibr.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ibr.Api.Controllers;

public sealed record ImportacionMapearRequest(int LoteId);
public sealed record ImportacionAsignarRequest(int LoteId, string? Periodo);
public sealed record ImportacionAcumuladasRequest(int LoteId, IReadOnlyList<int>? FilasStaging);

public sealed record ImportacionSolicitudDto(
    int SolicitudId,
    int EmployeeId,
    string Empleado,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Dias,
    string EstadoMapeo,
    string? Periodo);

public sealed record ImportacionStagingRowDto(
    int StagingId,
    int FilaExcel,
    int? EmployeeId,
    string? Empleado,
    string Periodo,
    DateOnly? InicioPeriodo,
    DateOnly? FinPeriodo,
    string TipoBolsa,
    decimal Ganadas,
    decimal Tomadas,
    decimal Compensadas,
    decimal Adelantadas,
    decimal Vencidas,
    decimal Truncas,
    decimal SaldoPendiente,
    string EstadoValidacion,
    string? DetalleValidacion,
    bool ConvertidaAcumulada,
    decimal Acumuladas);

/// <summary>
/// Mesa de trabajo de Remuneraciones. Lectura y escritura tienen políticas distintas; el borrado de
/// auditoría exige además el rol más alto. Todo recurso se valida contra IBR Perú (CompanyID = 2):
/// un id inexistente y uno de otra empresa responden exactamente igual (404).
/// </summary>
[ApiController]
[Route("api/remuneraciones")]
public sealed class RemuneracionesController(
    IRemuneracionesWorkbenchService workbench,
    IRemuneracionesImportacionService importacion,
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    ILogger<RemuneracionesController> logger) : ControllerBase
{
    private const int IbrCompanyId = 2;
    private const long MaxImportFileBytes = 25 * 1024 * 1024;

    /// <summary>
    /// Paso 1 del asistente: recibe el Excel, valida sus 22 columnas, lo guarda en staging y devuelve
    /// el diff contra la versión vigente. Bajo suplantación la escritura queda bloqueada por el filtro.
    /// </summary>
    [HttpPost("importacion/preview")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    [RequestSizeLimit(MaxImportFileBytes)]
    public async Task<ActionResult<ImportacionPreviewDto>> PrevisualizarImportacion(
        [FromForm] IFormFile? archivo,
        [FromForm] string? fechaCorte,
        CancellationToken cancellationToken)
    {
        if (archivo is null || archivo.Length == 0)
        {
            return Problem(title: "Archivo requerido", detail: "Adjunta el Excel del reporte de vacaciones.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var extension = Path.GetExtension(archivo.FileName);
        if (!string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(extension, ".xlsm", StringComparison.OrdinalIgnoreCase))
        {
            return Problem(title: "Formato no soportado", detail: "El archivo debe ser .xlsx o .xlsm.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        DateOnly corte;
        if (string.IsNullOrWhiteSpace(fechaCorte))
        {
            corte = clock.PeruToday();
        }
        else if (!DateOnly.TryParse(fechaCorte, out corte))
        {
            return Problem(title: "Fecha de corte inválida", detail: "Usa el formato AAAA-MM-DD.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            await using var stream = archivo.OpenReadStream();
            var result = await importacion.PrevisualizarAsync(
                new ImportacionArchivo(stream, archivo.FileName),
                corte,
                User.Identity?.Name ?? "desconocido",
                cancellationToken);

            logger.LogInformation(
                "Importación (paso 1): lote staging {LoteId}, {Filas} filas, {Diferencias} diferencias.",
                result.LoteId, result.FilasLeidas, result.Diferencias);
            return Ok(result);
        }
        catch (InvalidDataException exception)
        {
            return Problem(title: "El Excel no es válido", detail: exception.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// Paso 2 del asistente: mapea FIFO las solicitudes aprobadas a los periodos del staging y
    /// devuelve el resumen (días Adelantadas/Legales y sobrantes pendientes de asignar).
    /// </summary>
    [HttpPost("importacion/mapear")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<ImportacionMapeoDto>> MapearImportacion(
        [FromBody] ImportacionMapearRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || request.LoteId <= 0)
        {
            return Problem(title: "Lote requerido", detail: "Indica el LoteID del staging a mapear.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            var result = await importacion.MapearSolicitudesAsync(request.LoteId, cancellationToken);
            logger.LogInformation(
                "Importación (paso 2): lote {LoteId}, {Mapeadas} mapeadas, {Pendientes} pendientes.",
                result.LoteId, result.SolicitudesMapeadas, result.SolicitudesPendientes);
            return Ok(result);
        }
        catch (InvalidOperationException exception)
        {
            return Problem(title: "No se pudo mapear el lote", detail: exception.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// Asignación manual de una solicitud a un periodo del staging, para cuando el FIFO deja sobrantes.
    /// </summary>
    [HttpPut("importacion/solicitud/{solicitudId:int}/asignar")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<ImportacionAsignacionDto>> AsignarSolicitud(
        int solicitudId,
        [FromBody] ImportacionAsignarRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || request.LoteId <= 0 || string.IsNullOrWhiteSpace(request.Periodo))
        {
            return Problem(title: "Asignación incompleta", detail: "Indica LoteId y Periodo del staging.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            return Ok(await importacion.AsignarSolicitudAsync(
                solicitudId, request.LoteId, request.Periodo, cancellationToken));
        }
        catch (InvalidOperationException exception)
        {
            return Problem(title: "No se pudo asignar la solicitud", detail: exception.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// Paso 3a: valida que los días Compensados del staging estén respaldados por un acuerdo de compra.
    /// </summary>
    [HttpPost("importacion/validar-compras")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<ImportacionValidacionComprasDto>> ValidarCompras(
        [FromBody] ImportacionMapearRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || request.LoteId <= 0)
        {
            return Problem(title: "Lote requerido", detail: "Indica el LoteID del staging.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            return Ok(await importacion.ValidarComprasAsync(request.LoteId, cancellationToken));
        }
        catch (InvalidOperationException exception)
        {
            return Problem(title: "No se pudo validar las compras", detail: exception.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// Paso 3b: convierte filas seleccionadas de Legales vencidas a Legales_Acumuladas.
    /// </summary>
    [HttpPost("importacion/acumuladas")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<ImportacionAcumuladasDto>> ProcesarAcumuladas(
        [FromBody] ImportacionAcumuladasRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || request.LoteId <= 0 || request.FilasStaging is null || request.FilasStaging.Count == 0)
        {
            return Problem(title: "Selección requerida", detail: "Indica el LoteID y las filas de staging a convertir.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            return Ok(await importacion.ProcesarAcumuladasAsync(
                request.LoteId, request.FilasStaging, cancellationToken));
        }
        catch (InvalidOperationException exception)
        {
            return Problem(title: "No se pudo convertir a acumuladas", detail: exception.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// Paso 3c: publica el lote de staging como versión vigente del ledger, en una sola transacción.
    /// </summary>
    [HttpPost("importacion/publicar")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<ImportacionPublicacionDto>> PublicarImportacion(
        [FromBody] ImportacionMapearRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || request.LoteId <= 0)
        {
            return Problem(title: "Lote requerido", detail: "Indica el LoteID a publicar.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            var result = await importacion.PublicarAsync(request.LoteId, cancellationToken);
            logger.LogInformation(
                "Importación publicada: lote {LoteId}, {Empleados} empleados, {Filas} filas.",
                result.LoteId, result.EmpleadosActualizados, result.FilasInsertadas);
            return Ok(result);
        }
        catch (InvalidOperationException exception)
        {
            return Problem(title: "No se pudo publicar la importación", detail: exception.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>Solicitudes aprobadas del lote con su estado de mapeo (solo lectura para el stepper).</summary>
    [HttpGet("importacion/lote/{loteId:int}/solicitudes")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<IReadOnlyList<ImportacionSolicitudDto>>> SolicitudesDelLote(
        int loteId,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var employeeIds = await db.StgReporteExcels
            .AsNoTracking()
            .Where(row => row.LoteId == loteId && row.EmployeeId != null)
            .Select(row => row.EmployeeId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);

        if (employeeIds.Count == 0) return Ok(Array.Empty<ImportacionSolicitudDto>());

        var mappings = await db.StgMapeoSolicitudes
            .AsNoTracking()
            .Where(mapping => mapping.LoteId == loteId)
            .ToDictionaryAsync(mapping => mapping.SolicitudId, mapping => mapping.Period, cancellationToken);

        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => employeeIds.Contains(request.EmployeeId)
                && request.Status == "approved"
                && request.RequiereAuditoria != true)
            .OrderBy(request => request.EmployeeId)
            .ThenBy(request => request.StartDate)
            .Select(request => new
            {
                request.VacationId,
                request.EmployeeId,
                Empleado = request.Employee.FullName,
                request.StartDate,
                request.EndDate,
                Dias = request.CalendarDays,
                request.EstadoMapeo,
            })
            .ToListAsync(cancellationToken);

        return Ok(requests
            .Select(request => new ImportacionSolicitudDto(
                request.VacationId,
                request.EmployeeId,
                request.Empleado,
                request.StartDate,
                request.EndDate,
                request.Dias,
                request.EstadoMapeo,
                mappings.GetValueOrDefault(request.VacationId)))
            .ToList());
    }

    /// <summary>Filas crudas del staging del lote (solo lectura para los pasos 2 y 3).</summary>
    [HttpGet("importacion/lote/{loteId:int}/staging")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<IReadOnlyList<ImportacionStagingRowDto>>> StagingDelLote(
        int loteId,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var rows = await db.StgReporteExcels
            .AsNoTracking()
            .Where(row => row.LoteId == loteId)
            .OrderBy(row => row.FilaExcel)
            .Select(row => new ImportacionStagingRowDto(
                row.Id,
                row.FilaExcel,
                row.EmployeeId,
                row.Employee != null ? row.Employee.FullName : row.FullName,
                row.Period,
                row.PeriodStartDate,
                row.PeriodEndDate,
                row.BagType,
                row.EarnedDays,
                row.TakenDays,
                row.CompensatedDays,
                row.AdvancedDays,
                row.ExpiredDays,
                row.TruncatedDays,
                row.PendingBalance,
                row.ValidationStatus,
                row.ValidationDetail,
                row.IsAccumulatedConverted,
                row.AccumulatedDays))
            .ToListAsync(cancellationToken);

        return Ok(rows);
    }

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
                ledgerId, request, cancellationToken, User.GetUserId()));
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
                employeeId, cancellationToken, User.GetUserId()));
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
            employeeId, cancellationToken, User.GetUserId()));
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
