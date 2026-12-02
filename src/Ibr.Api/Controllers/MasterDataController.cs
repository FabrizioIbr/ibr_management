using Ibr.Application.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Ibr.Api.Controllers;

public sealed record InyectarC1Request(DateOnly FechaCorte);
public sealed record ConsolidarC4Request(int? LoteId);

/// <summary>
/// Flujos retirados de la Base Maestra (importación C1 y consolidación histórica).
/// Se conservan las rutas y la política de autorización para devolver un 410 explícito,
/// sin exponer operaciones de escritura. Los servicios compartidos siguen registrados
/// para las funcionalidades vigentes que los consumen internamente.
/// </summary>
[ApiController]
[Authorize(Policy = PortalPolicies.EffectiveStaff)]
[Route("api/base-maestra")]
public sealed class MasterDataController : ControllerBase
{
    [HttpGet("previsualizar")]
    public ActionResult Previsualizar(CancellationToken cancellationToken) => Retired();

    [HttpPost("inyectar-c1")]
    public ActionResult InyectarC1([FromBody] InyectarC1Request? request, CancellationToken cancellationToken) => Retired();

    [HttpPost("consolidar-c4-camino-feliz")]
    public ActionResult ConsolidarC4CaminoFeliz([FromBody] ConsolidarC4Request? request, CancellationToken cancellationToken) => Retired();

    [HttpPost("auditoria-descuadres")]
    public ActionResult AuditoriaDescuadres([FromQuery] int? loteId, CancellationToken cancellationToken) => Retired();

    [HttpPost("consolidar-c4-final")]
    public ActionResult ConsolidarC4Final([FromBody] ConsolidarC4Request? request, CancellationToken cancellationToken) => Retired();

    private ObjectResult Retired() => Problem(
        title: "Flujo retirado",
        detail: "La importación C1 y la consolidación histórica de la Base Maestra ya no están disponibles. Sus tablas y servicios internos se conservan.",
        statusCode: StatusCodes.Status410Gone);
}
