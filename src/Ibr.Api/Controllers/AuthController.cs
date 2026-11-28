using Ibr.Application.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ibr.Api.Controllers;

/// <summary>
/// Único punto de entrada a la aplicación. No existe login con contraseña: el reto siempre es
/// contra Microsoft Entra ID y la sesión vive en la cookie de la app.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/auth")]
public sealed class AuthController : ControllerBase
{
    [HttpGet("microsoft")]
    public IActionResult Microsoft([FromQuery] string? returnUrl)
    {
        // Doble gate: sanitizer propio (doble codificación) + Url.IsLocalUrl del framework.
        var candidate = ReturnUrlSanitizer.Local(returnUrl);
        var redirect = Url.IsLocalUrl(candidate) ? candidate : ReturnUrlSanitizer.Default;

        return Challenge(
            new AuthenticationProperties { RedirectUri = redirect },
            AuthSchemes.Entra);
    }

    [HttpPost("logout")]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

        return NoContent();
    }
}
