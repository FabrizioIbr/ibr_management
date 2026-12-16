using System.Security.Claims;
using Ibr.Application.Integrations;
using Ibr.Domain.Entities;
using Ibr.Application.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Hosting;

namespace Ibr.Api.Controllers;

/// <summary>Filtros opcionales de una corrida manual por documento o colaborador.</summary>
public sealed record IntegrationRunRequest(
    IReadOnlyList<string>? DocumentNumbers = null,
    int? EmployeeId = null,
    IReadOnlyList<int>? EmployeeIds = null,
    IReadOnlyList<int>? NotificationIds = null);

[ApiController]
[Authorize(Policy = Ibr.Application.Auth.PortalPolicies.IntegrationsAdmin)]
[Route("api/integrations")]
public sealed class IntegrationsController(
    IIntegrationRunner runner,
    IIntegrationConnectionTester tester,
    IHostEnvironment environment) : ControllerBase
{
    /// <summary>
    /// Diagnóstico de una conexión: si su clave de configuración tiene valor y qué responde el
    /// proveedor. Solo en Development. La respuesta no incluye el token, ni parte de él, ni su longitud.
    /// </summary>
    [HttpPost("connections/{id:int}/test")]
    public async Task<ActionResult<ConnectionTestResult>> Test(int id, CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
        {
            return NotFound();
        }

        return Ok(await tester.TestAsync(id, cancellationToken));
    }

    /// <summary>Ejecuta un endpoint a mano. Respeta <c>AllowManualRun</c> y deja la corrida en IntegrationRuns.</summary>
    [HttpPost("endpoints/{id:int}/run")]
    public async Task<ActionResult<IntegrationRunSummary>> Run(
        int id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] IntegrationRunRequest? request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await runner.RunAsync(
                id,
                IntegrationTrigger.Manual,
                CurrentUserId,
                request?.DocumentNumbers,
                cancellationToken,
                employeeId: request?.EmployeeId,
                employeeIds: request?.EmployeeIds,
                notificationIds: request?.NotificationIds));
        }
        catch (InvalidOperationException exception)
        {
            return Problem(title: "No se pudo ejecutar la integración", detail: exception.Message);
        }
    }

    /// <summary>UserID de la sesión, o null si el token no lo trae (queda como ejecución sin usuario).</summary>
    private int? CurrentUserId =>
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
