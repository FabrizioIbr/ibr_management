using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ibr.Api.Controllers;

/// <summary>
/// Libro de movimientos de vacaciones. Lectura y escritura con políticas distintas de
/// Remuneraciones; la escritura además respeta el guard de suplantación en el servicio.
/// El saldo se calcula desde los movimientos: no hay tabla de saldo que actualizar.
/// </summary>
[ApiController]
[Route("api/vacaciones/movimientos")]
public sealed class VacationMovementsController(IVacationMovementService movements) : ControllerBase
{
    [HttpGet("{employeeId:int}/saldo")]
    [Authorize(Policy = PortalPolicies.RemuneracionesRead)]
    public async Task<ActionResult<VacationMovementBalanceDto>> GetSaldo(
        int employeeId,
        CancellationToken cancellationToken) =>
        Ok(await movements.GetBalanceAsync(employeeId, cancellationToken));

    [HttpPost("devengo")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<VacationMovementDto>> RegistrarDevengo(
        [FromBody] VacationAccrualInput input,
        CancellationToken cancellationToken) =>
        Ok(await movements.RegistrarDevengoAsync(input, cancellationToken));

    [HttpPost("goce")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<VacationMovementDto>> RegistrarGoce(
        [FromBody] VacationGoceInput input,
        CancellationToken cancellationToken) =>
        Ok(await movements.RegistrarGoceAsync(input, cancellationToken));

    [HttpPost("traspaso")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<VacationMovementPairDto>> RegistrarTraspaso(
        [FromBody] VacationTransferInput input,
        CancellationToken cancellationToken) =>
        Ok(await movements.RegistrarTraspasoAsync(input, cancellationToken));

    [HttpPost("vencimiento")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<VacationMovementPairDto>> RegistrarVencimiento(
        [FromBody] VacationExpirationInput input,
        CancellationToken cancellationToken) =>
        Ok(await movements.RegistrarVencimientoAsync(input, cancellationToken));

    [HttpPost("compensacion")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<VacationMovementDto>> RegistrarCompensacion(
        [FromBody] VacationCompensationInput input,
        CancellationToken cancellationToken) =>
        Ok(await movements.RegistrarCompensacionAsync(input, cancellationToken));

    [HttpPost("{movementId:int}/anular")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<VacationMovementDto>> Anular(
        int movementId,
        [FromBody] VacationVoidInput input,
        CancellationToken cancellationToken) =>
        Ok(await movements.AnularAsync(movementId, input, cancellationToken));

    /// <summary>
    /// Carga manual de la apertura histórica de un empleado (una fila por periodo y bolsa).
    /// No usa Excel, ApiBuk ni LedgerFinal como fuente.
    /// </summary>
    [HttpPost("apertura")]
    [Authorize(Policy = PortalPolicies.RemuneracionesWrite)]
    public async Task<ActionResult<IReadOnlyList<VacationMovementDto>>> RegistrarApertura(
        [FromBody] VacationOpeningInput input,
        CancellationToken cancellationToken) =>
        Ok(await movements.RegistrarAperturaAsync(input, cancellationToken));
}
