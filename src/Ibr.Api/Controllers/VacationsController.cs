using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Api.Controllers;

[ApiController]
[Route("api/vacations")]
public sealed class VacationsController(
    IVacationAdminService vacations,
    IVacationTeamService team,
    IDbContextFactory<IbrDbContext> dbContextFactory,
    ICurrentUserAccessor currentUser) : ControllerBase
{
    private const int IbrCompanyId = 2;

    [HttpGet("kpis")]
    [Authorize(Policy = PortalPolicies.ControlVacaciones)]
    public async Task<ActionResult<VacationKpisDto>> Kpis(CancellationToken cancellationToken) =>
        Ok(await vacations.GetKpisAsync(cancellationToken));

    [HttpGet("requests")]
    [Authorize(Policy = PortalPolicies.ControlVacaciones)]
    public async Task<ActionResult<IReadOnlyList<VacationRequestDto>>> Requests(
        [FromQuery] string? employee,
        [FromQuery] DateOnly? startFrom,
        [FromQuery] string? status,
        CancellationToken cancellationToken) =>
        Ok(await vacations.SearchRequestsAsync(new VacationRequestFilterDto(employee, startFrom, status), cancellationToken));

    [HttpGet("employees")]
    [Authorize(Policy = PortalPolicies.ControlVacaciones)]
    public async Task<ActionResult<IReadOnlyList<EmployeeSearchDto>>> Employees(
        [FromQuery] string? term,
        CancellationToken cancellationToken) =>
        Ok(await vacations.SearchEmployeesAsync(term ?? string.Empty, cancellationToken));

    [HttpGet("employees/{employeeId:int}")]
    [Authorize(Policy = PortalPolicies.ControlVacaciones)]
    public async Task<ActionResult<EmployeeVacationDto>> EmployeeVacations(
        int employeeId,
        CancellationToken cancellationToken)
    {
        // Fuera de IBR Perú o fuera del árbol del jefe: mismo 404 que un id inexistente.
        if (!await IsInScopeAsync(employeeId, cancellationToken)) return NotFound();

        var result = await vacations.GetEmployeeVacationsAsync(employeeId, cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    private async Task<bool> IsInScopeAsync(int employeeId, CancellationToken cancellationToken)
    {
        var effective = await currentUser.ResolveAsync(User, cancellationToken);
        var bossEmployeeId = effective.EmployeeId;
        if (bossEmployeeId is null or <= 0 || employeeId <= 0) return false;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var sameCompany = await db.Employees
            .AsNoTracking()
            .AnyAsync(employee => employee.EmployeeId == employeeId && employee.CompanyId == IbrCompanyId, cancellationToken);

        if (!sameCompany) return false;

        return await team.IsInScopeAsync(bossEmployeeId.Value, employeeId, cancellationToken);
    }
}
