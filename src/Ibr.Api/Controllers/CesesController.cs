using Ibr.Application.Auth;
using Ibr.Application.Ceses;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ibr.Api.Controllers;

/// <summary>
/// Backend interno de ceses y liquidaciones. Lectura y escritura usan las políticas de
/// Remuneraciones; ninguna escritura ocurre bajo suplantación porque los servicios validan el guard.
/// </summary>
[ApiController]
[Route("api/ceses")]
public sealed class CesesController(
    ICesadoService cesados,
    ICesesDiagnosticoService diagnostico,
    IBukEmployeeIndividualService buk,
    IActivoVerificacionService activos,
    ILiberacionService liberacion,
    IZohoKardexSyncService kardexSync,
    IZohoTrasladoSyncService trasladoSync) : ControllerBase
{
    private const int IbrCompanyId = 2;

    [HttpGet("expedientes")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<IReadOnlyList<CesadoExpedienteResumenDto>>> List(
        [FromQuery] string? term,
        [FromQuery] string? estado,
        [FromQuery] bool incluirInactivos = false,
        CancellationToken cancellationToken = default)
    {
        var items = await cesados.ListAsync(term, estado, incluirInactivos, cancellationToken);
        return Ok(items.Where(item => item.CompanyID is null || item.CompanyID == IbrCompanyId).ToList());
    }

    [HttpGet("expedientes/diagnostico")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<DiagnosticoExpedientesDto>> Diagnostico(CancellationToken cancellationToken) =>
        Ok(await cesados.DiagnoseAsync(cancellationToken));

    [HttpGet("diagnostico/expediente/{cesadoProcesoId:int}")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<DiagnosticoCeseDto>> DiagnosticoExpediente(
        int cesadoProcesoId,
        [FromQuery] int? connectionId,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await diagnostico.DiagnoseExpedienteAsync(cesadoProcesoId, connectionId, cancellationToken);
            if (result.Empleado?.CompanyID is not null && result.Empleado.CompanyID != IbrCompanyId) return NotFound();
            if (result.Expedientes.Any(item => item.CompanyID is not null && item.CompanyID != IbrCompanyId)) return NotFound();
            return Ok(result);
        }
        catch (InvalidOperationException exception)
        {
            return NotFound(new { message = exception.Message });
        }
    }

    [HttpGet("diagnostico/documento")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<DiagnosticoCeseDto>> DiagnosticoDocumento(
        [FromQuery] string documento,
        [FromQuery] int? connectionId,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await diagnostico.DiagnoseDocumentoAsync(documento, connectionId, cancellationToken);
            if (result.Empleado?.CompanyID is not null && result.Empleado.CompanyID != IbrCompanyId) return NotFound();
            if (result.Expedientes.Any(item => item.CompanyID is not null && item.CompanyID != IbrCompanyId)) return NotFound();
            return Ok(result);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }
    [HttpGet("expedientes/{cesadoProcesoId:int}")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<CesadoExpedienteDetalleDto>> Get(
        int cesadoProcesoId,
        CancellationToken cancellationToken)
    {
        var item = await cesados.GetAsync(cesadoProcesoId, true, cancellationToken);
        if (item is null) return NotFound();
        if (item.CompanyID is not null && item.CompanyID != IbrCompanyId) return NotFound();
        return Ok(item);
    }

    [HttpPost("expedientes")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<CesadoExpedienteDetalleDto>> Create(
        [FromBody] CrearCesadoRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var created = await cesados.CreateAsync(request, cancellationToken);
            return CreatedAtAction(nameof(Get), new { cesadoProcesoId = created.CesadoProcesoID }, created);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPut("expedientes/{cesadoProcesoId:int}")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<CesadoExpedienteDetalleDto>> Update(
        int cesadoProcesoId,
        [FromBody] ActualizarCesadoRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var updated = await cesados.UpdateAsync(cesadoProcesoId, request, cancellationToken);
            if (updated.CompanyID is not null && updated.CompanyID != IbrCompanyId) return NotFound();
            return Ok(updated);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPost("expedientes/{cesadoProcesoId:int}/desactivar")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<IActionResult> Deactivate(
        int cesadoProcesoId,
        [FromBody] DesactivarCesadoRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            await cesados.DeactivateAsync(cesadoProcesoId, request, cancellationToken);
            return NoContent();
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPost("expedientes/{cesadoProcesoId:int}/verificar-activos")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<VerificacionActivosResultDto>> VerificarActivos(
        int cesadoProcesoId,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await activos.VerifyAsync(cesadoProcesoId, cancellationToken));
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPost("expedientes/{cesadoProcesoId:int}/evaluar-liberacion")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<LiberacionEvaluacionDto>> EvaluarLiberacion(
        int cesadoProcesoId,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await liberacion.EvaluateAsync(cesadoProcesoId, cancellationToken));
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPost("expedientes/{cesadoProcesoId:int}/confirmar-liberacion")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<CesadoExpedienteDetalleDto>> ConfirmarLiberacion(
        int cesadoProcesoId,
        [FromBody] ConfirmarLiberacionRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await cesados.ConfirmarLiberacionAsync(cesadoProcesoId, request, cancellationToken));
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPost("expedientes/{cesadoProcesoId:int}/confirmar-ausencia-activos")]
    [Authorize(Policy = PortalPolicies.RemuneracionesAdmin)]
    public async Task<ActionResult<CesadoExpedienteDetalleDto>> ConfirmarAusenciaActivos(
        int cesadoProcesoId,
        [FromBody] ConfirmarAusenciaActivosRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await cesados.ConfirmarAusenciaActivosAsync(cesadoProcesoId, request, cancellationToken));
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPut("expedientes/{cesadoProcesoId:int}/liquidacion")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<CesadoExpedienteDetalleDto>> ActualizarLiquidacion(
        int cesadoProcesoId,
        [FromBody] ActualizarLiquidacionRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await cesados.ActualizarLiquidacionAsync(cesadoProcesoId, request, cancellationToken));
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPut("expedientes/{cesadoProcesoId:int}/finanzas")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<CesadoExpedienteDetalleDto>> RegistrarGestionFinanzas(
        int cesadoProcesoId,
        [FromBody] RegistrarGestionFinanzasRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await cesados.RegistrarGestionFinanzasAsync(cesadoProcesoId, request, cancellationToken));
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPost("expedientes/{cesadoProcesoId:int}/pago")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<CesadoExpedienteDetalleDto>> RegistrarPago(
        int cesadoProcesoId,
        [FromBody] RegistrarPagoRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await cesados.RegistrarPagoAsync(cesadoProcesoId, request, cancellationToken));
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPut("expedientes/{cesadoProcesoId:int}/pago")]
    [Authorize(Policy = PortalPolicies.RemuneracionesAdmin)]
    public async Task<ActionResult<CesadoExpedienteDetalleDto>> CorregirPago(
        int cesadoProcesoId,
        [FromBody] CorregirPagoRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await cesados.CorregirPagoAsync(cesadoProcesoId, request, cancellationToken));
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }
    [HttpPost("expedientes/{cesadoProcesoId:int}/sincronizar-zoho")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<object>> SincronizarZoho(
        int cesadoProcesoId,
        CancellationToken cancellationToken)
    {
        var item = await cesados.GetAsync(cesadoProcesoId, true, cancellationToken);
        if (item is null) return NotFound();
        if (string.IsNullOrWhiteSpace(item.Documento))
        {
            return BadRequest(new { message = "El empleado no tiene documento registrado." });
        }

        var kardex = await kardexSync.SyncByDocumentAsync(item.Documento, cancellationToken);
        var solicitudes = await trasladoSync.SyncByDocumentAsync(item.Documento, cancellationToken);
        return Ok(new { kardex, solicitudes });
    }

    [HttpGet("empleados")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<IReadOnlyList<BukEmpleadoLocalDto>>> Empleados(
        [FromQuery] string? term,
        CancellationToken cancellationToken) =>
        Ok(await buk.SearchLocalAsync(term ?? string.Empty, cancellationToken));

    [HttpGet("buk/vinculos")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<IReadOnlyList<BukVinculoDto>>> Vinculos(
        [FromQuery] int connectionId,
        [FromQuery] string documento,
        CancellationToken cancellationToken)
    {
        if (connectionId <= 0 || string.IsNullOrWhiteSpace(documento))
        {
            return BadRequest(new { message = "Indica connectionId y documento." });
        }

        return Ok(await buk.FindLinksAsync(connectionId, documento, cancellationToken));
    }

    [HttpPost("buk/refrescar")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<BukRefrescoResultDto>> Refrescar(
        [FromBody] BukRefrescoRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ConnectionId <= 0 || request.EmployeeId <= 0)
        {
            return BadRequest(new { message = "Indica connectionId y employeeId." });
        }

        try
        {
            var result = await buk.RefreshAsync(request.ConnectionId, request.EmployeeId, cancellationToken);
            return result.Encontrado ? Ok(result) : NotFound(new { message = "Buk no devolvió el vínculo." });
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }
}

public sealed record BukRefrescoRequest(int ConnectionId, int EmployeeId);
