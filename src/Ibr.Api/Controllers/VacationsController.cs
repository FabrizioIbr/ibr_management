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

    private static readonly string[] AdminRoles = ["System_Admin", "RRHH"];

    [HttpGet("kpis")]
    [Authorize(Policy = PortalPolicies.ControlVacaciones)]
    public async Task<ActionResult<VacationKpisDto>> Kpis(CancellationToken cancellationToken)
    {
        var effective = await currentUser.ResolveAsync(User, cancellationToken);
        if (effective.EmployeeId is not > 0) return Forbid();

        var scope = await ResolveScopeAsync(effective, cancellationToken);
        return Ok(await vacations.GetKpisAsync(scope, cancellationToken));
    }

    [HttpGet("requests")]
    [Authorize(Policy = PortalPolicies.ControlVacaciones)]
    public async Task<ActionResult<IReadOnlyList<VacationRequestDto>>> Requests(
        [FromQuery] string? employee,
        [FromQuery] DateOnly? startFrom,
        [FromQuery] string? status,
        CancellationToken cancellationToken)
    {
        var effective = await currentUser.ResolveAsync(User, cancellationToken);
        if (effective.EmployeeId is not > 0) return Forbid();

        var scope = await ResolveScopeAsync(effective, cancellationToken);
        return Ok(await vacations.SearchRequestsAsync(
            new VacationRequestFilterDto(employee, startFrom, status), scope, cancellationToken));
    }

    [HttpGet("employees")]
    [Authorize(Policy = PortalPolicies.ControlVacaciones)]
    public async Task<ActionResult<IReadOnlyList<EmployeeSearchDto>>> Employees(
        [FromQuery] string? term,
        CancellationToken cancellationToken)
    {
        var effective = await currentUser.ResolveAsync(User, cancellationToken);
        if (effective.EmployeeId is not > 0) return Forbid();

        var scope = await ResolveScopeAsync(effective, cancellationToken);
        return Ok(await vacations.SearchEmployeesAsync(term ?? string.Empty, scope, cancellationToken));
    }

    [HttpGet("employees/{employeeId:int}")]
    [Authorize(Policy = PortalPolicies.ControlVacaciones)]
    public async Task<ActionResult<EmployeeVacationDto>> EmployeeVacations(
        int employeeId,
        CancellationToken cancellationToken)
    {
        var effective = await currentUser.ResolveAsync(User, cancellationToken);
        if (effective.EmployeeId is not > 0) return Forbid();
        if (!await IsInScopeAsync(effective, employeeId, cancellationToken)) return NotFound();

        var result = await vacations.GetEmployeeVacationsAsync(employeeId, cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    /// <summary>
    /// Ámbito efectivo: Admin/RRHH conservan alcance global; un usuario ordinario queda limitado
    /// a su árbol operativo. Una colección vacía no devuelve filas.
    /// </summary>
    private async Task<IReadOnlyCollection<int>?> ResolveScopeAsync(
        EffectiveUserContext effective,
        CancellationToken cancellationToken)
    {
        if (IsAdmin(effective)) return null;
        return await team.GetScopedEmployeeIdsAsync(effective.EmployeeId!.Value, cancellationToken);
    }

    private async Task<bool> IsInScopeAsync(
        EffectiveUserContext effective,
        int employeeId,
        CancellationToken cancellationToken)
    {
        if (employeeId <= 0) return false;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var sameCompany = await db.Employees
            .AsNoTracking()
            .AnyAsync(employee => employee.EmployeeId == employeeId && employee.CompanyId == IbrCompanyId, cancellationToken);

        if (!sameCompany) return false;

        if (IsAdmin(effective)) return true;

        return await team.IsInScopeAsync(effective.EmployeeId!.Value, employeeId, cancellationToken);
    }

    private static bool IsAdmin(EffectiveUserContext effective) =>
        AdminRoles.Any(role => effective.Roles.Contains(role, StringComparer.OrdinalIgnoreCase));
}
