using Ibr.Application.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ibr.Api.Controllers;

[ApiController]
[Route("api/users")]
public sealed class UsersController(IUserService users) : ControllerBase
{
    /// <summary>Directorio para selectores. Solo datos mínimos: sin correos ni identidad externa.</summary>
    [HttpGet]
    [Authorize(Policy = Ibr.Application.Auth.PortalPolicies.GestionMaestros)]
    public async Task<ActionResult<IReadOnlyList<UserSummaryDto>>> GetAll(CancellationToken cancellationToken)
    {
        var result = await users.GetActiveAsync(cancellationToken);
        return Ok(result
            .Select(user => new UserSummaryDto(user.Id, user.FullName, user.PositionName))
            .ToList());
    }
}
