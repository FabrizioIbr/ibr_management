using System.Data.Common;
using Ibr.Application.MasterData;
using Ibr.Application.Vacations;
using Ibr.Application.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace Ibr.Api.Controllers;

public sealed record InyectarC1Request(DateOnly FechaCorte);
public sealed record ConsolidarC4Request(int? LoteId);

[ApiController]
[Authorize(Policy = PortalPolicies.EffectiveStaff)]
[Route("api/base-maestra")]
public sealed class MasterDataController(
    IReporteExcelImportService reporte,
    IVacationLedgerConsolidator consolidador,
    ILogger<MasterDataController> logger) : ControllerBase
{
    /// <summary>Lee el Excel y devuelve el conteo por DNI, sin escribir (Capa 1 vista previa).</summary>
    [HttpGet("previsualizar")]
    public async Task<ActionResult<ReporteExcelPreview>> Previsualizar(CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await reporte.PrevisualizarAsync(cancellationToken));
        }
        catch (Exception exception) when (IsExcelOrDbError(exception))
        {
            return Problem(title: "No se pudo leer el Excel maestro", detail: exception.Message,
                statusCode: exception is SqlException { Number: -2 } ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// Inyecta el Excel <b>crudo</b> en <c>Vacaciones_ReporteExcel</c> (Capa 1). Una fila del Excel =
    /// una fila en la tabla; no fusiona Legales con Legales vencidas ni calcula saldos.
    /// </summary>
    [HttpPost("inyectar-c1")]
    public async Task<ActionResult<ReporteExcelImportResult>> InyectarC1(
        [FromBody] InyectarC1Request? request,
        CancellationToken cancellationToken)
    {
        var fecha = request?.FechaCorte ?? DateOnly.FromDateTime(DateTime.UtcNow);
        try
        {
            var result = await reporte.ImportarCrudoAsync(fecha, cancellationToken);
            logger.LogInformation("Capa 1 cargada: lote {LoteId}, {Filas} filas ({SinEmpleado} sin EmployeeID).",
                result.LoteId, result.FilasInsertadas, result.FilasSinEmpleado);
            return Ok(result);
        }
        catch (Exception exception) when (IsExcelOrDbError(exception))
        {
            return Problem(title: "No se pudo inyectar el Excel en la Capa 1", detail: exception.Message,
                statusCode: exception is SqlException { Number: -2 } ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// Capa 4 — camino feliz: espeja el Excel (C1) en <c>Vacaciones_LedgerFinal</c> fila por fila.
    /// Opcionalmente recibe <c>LoteId</c>; si no, usa el último lote cargado.
    /// </summary>
    [HttpPost("consolidar-c4-camino-feliz")]
    public async Task<ActionResult<LedgerConsolidationResult>> ConsolidarC4CaminoFeliz(
        [FromBody] ConsolidarC4Request? request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await consolidador.ConsolidarCaminoFelizAsync(request?.LoteId, cancellationToken);
            logger.LogInformation(
                "C4 consolidada (camino feliz) desde lote {Lote}: {Filas} filas ({Legales} Legales, {Vencidas} Legales vencidas) para {Empleados} empleados.",
                result.LoteOrigen, result.FilasTotales, result.FilasLegales, result.FilasLegalesVencidas, result.EmpleadosProcesados);
            return Ok(result);
        }
        catch (Exception exception) when (IsExcelOrDbError(exception) || exception is InvalidOperationException)
        {
            return Problem(title: "No se pudo consolidar la Capa 4", detail: exception.Message,
                statusCode: exception is SqlException { Number: -2 } ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// Auditoría de 5 filtros (Legales, Vencidas, Solicitudes, Compras, Acumulaciones; sin Truncas),
    /// por empleado y año. Compara C1 (Excel) vs C3 (ApiBuk/solicitudes) vs C2 (locales) y REEMPLAZA
    /// las filas del lote en <c>Vacaciones_Conciliacion</c>. Devuelve el resumen por tipo y una muestra.
    /// </summary>
    [HttpPost("auditoria-descuadres")]
    public async Task<ActionResult<AuditoriaFiltrosReport>> AuditoriaDescuadres(
        [FromQuery] int? loteId,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await consolidador.AuditarDescuadresAsync(loteId, cancellationToken));
        }
        catch (Exception exception) when (IsExcelOrDbError(exception) || exception is InvalidOperationException)
        {
            return Problem(title: "No se pudo ejecutar la auditoría de descuadres", detail: exception.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// Consolidación FINAL de C4: espeja TODAS las filas de C1 y aplica Truncas (ApiBuk proporcional),
    /// Acumulaciones (Convenios_Acumulacion: MaximoGoce +1 año) y Compras (Acuerdos_Compra: Compensadas).
    /// No toca <c>Vacaciones_Conciliacion</c>. Idempotente por lote.
    /// </summary>
    [HttpPost("consolidar-c4-final")]
    public async Task<ActionResult<ConsolidacionFinalC4Result>> ConsolidarC4Final(
        [FromBody] ConsolidarC4Request? request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await consolidador.ConsolidarFinalAsync(request?.LoteId, cancellationToken);
            logger.LogInformation(
                "C4 final: lote {Lote} -> {EnC4} empleados, {Filas} filas ({Legales} Legales, {Vencidas} Vencidas); ajustes: {Truncas} truncas, {Acum} acumuladas (+1a), {Comp} compras.",
                result.LoteOrigen, result.EmpleadosEnC4, result.FilasTotales, result.FilasLegales, result.FilasLegalesVencidas, result.TruncasActualizadas, result.AcumulacionesActualizadas, result.ComprasActualizadas);
            return Ok(result);
        }
        catch (Exception exception) when (IsExcelOrDbError(exception) || exception is InvalidOperationException)
        {
            return Problem(title: "No se pudo consolidar la C4 final", detail: exception.Message,
                statusCode: exception is SqlException { Number: -2 } ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status400BadRequest);
        }
    }

    private static bool IsExcelOrDbError(Exception exception) =>
        exception is FileNotFoundException or InvalidDataException or UnauthorizedAccessException or DbException;
}
