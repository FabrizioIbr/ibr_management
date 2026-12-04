using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Api.Controllers;

[ApiController]
[Authorize(Policy = PortalPolicies.ControlVacaciones)]
[Route("api/vacaciones")]
public sealed class VacationTeamController(
    IVacationTeamService team,
    ICurrentUserAccessor currentUser,
    IDbContextFactory<IbrDbContext> dbContextFactory) : ControllerBase
{
    [HttpGet("dashboard")]
    public async Task<ActionResult<VacationDashboardDto>> Dashboard(CancellationToken cancellationToken)
    {
        var employeeId = await EffectiveIbrEmployeeAsync(cancellationToken);
        if (employeeId is null) return NotFound();

        return Ok(await team.GetDashboardAsync(employeeId.Value, unrestricted: false, cancellationToken));
    }

    [HttpGet("saldos")]
    public async Task<ActionResult<IReadOnlyList<VacationBalanceDto>>> Saldos(CancellationToken cancellationToken)
    {
        var employeeId = await EffectiveIbrEmployeeAsync(cancellationToken);
        if (employeeId is null) return NotFound();

        return Ok(await team.GetBalancesAsync(employeeId.Value, unrestricted: false, cancellationToken));
    }

    [HttpGet("solicitudes")]
    public async Task<ActionResult<IReadOnlyList<VacationRequestDto>>> Solicitudes(
        [FromQuery] string? status,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] string? employee,
        CancellationToken cancellationToken)
    {
        var employeeId = await EffectiveIbrEmployeeAsync(cancellationToken);
        if (employeeId is null) return NotFound();

        return Ok(await team.GetTeamRequestsAsync(
            employeeId.Value, unrestricted: false, status, from, to, employee, cancellationToken));
    }

    [HttpGet("periodos/{employeeId:int}")]
    public async Task<ActionResult<EmployeeVacationDto>> Periodos(int employeeId, CancellationToken cancellationToken)
    {
        var bossEmployeeId = await EffectiveIbrEmployeeAsync(cancellationToken);
        if (bossEmployeeId is null) return NotFound();
        if (!await IsIbrEmployeeAsync(employeeId, cancellationToken)) return NotFound();

        var result = await team.GetMemberPeriodsAsync(bossEmployeeId.Value, employeeId, unrestricted: false, cancellationToken);
        return result is null ? Forbid() : Ok(result);
    }

    [HttpGet("colaborador/{employeeId:int}/resumen")]
    public async Task<ActionResult<VacationColaboradorResumenDto>> ColaboradorResumen(
        int employeeId,
        CancellationToken cancellationToken)
    {
        var bossEmployeeId = await EffectiveIbrEmployeeAsync(cancellationToken);
        if (bossEmployeeId is null) return NotFound();
        if (!await IsIbrEmployeeAsync(employeeId, cancellationToken)) return NotFound();

        var result = await team.GetColaboradorResumenAsync(
            bossEmployeeId.Value, employeeId, unrestricted: false, cancellationToken, includeAudit: false);
        return result is null ? NotFound() : Ok(result);
    }

    /// <summary>Empleado efectivo, exigiendo que pertenezca a IBR Perú (CompanyID = 2).</summary>
    private async Task<int?> EffectiveIbrEmployeeAsync(CancellationToken cancellationToken)
    {
        var effective = await currentUser.ResolveAsync(User, cancellationToken);
        if (effective.EmployeeId is not { } employeeId || employeeId <= 0) return null;

        return await IsIbrEmployeeAsync(employeeId, cancellationToken) ? employeeId : null;
    }

    private async Task<bool> IsIbrEmployeeAsync(int employeeId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Employees.AsNoTracking()
            .AnyAsync(employee => employee.EmployeeId == employeeId && employee.CompanyId == 2, cancellationToken);
    }
}
