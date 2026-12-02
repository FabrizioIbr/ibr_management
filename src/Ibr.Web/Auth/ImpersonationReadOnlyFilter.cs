using Ibr.Application.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Ibr.Web.Auth;

/// <summary>
/// La suplantación es de solo lectura absoluta en <c>/api</c>. Corre después de la autorización:
/// los métodos seguros pasan; las rutas de suplantación y autenticación quedan excluidas (el actor
/// debe poder iniciar, renovar y detener); cualquier otra mutación bajo suplantación devuelve 403
/// con el mismo cuerpo. Falla cerrado.
/// </summary>
public sealed class ImpersonationReadOnlyFilter : IAsyncActionFilter
{
    private static readonly object DeniedBody = new
    {
        message = "Modo lectura: no se permiten cambios durante la suplantación."
    };

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var request = context.HttpContext.Request;
        var method = request.Method;

        if (IsSafe(method)
            || request.Path.StartsWithSegments("/api/impersonation")
            || request.Path.StartsWithSegments("/api/auth")
            || !context.HttpContext.User.IsImpersonating())
        {
            await next();
            return;
        }

        context.Result = new ObjectResult(DeniedBody)
        {
            StatusCode = StatusCodes.Status403Forbidden
        };
    }

    private static bool IsSafe(string method) =>
        HttpMethods.IsGet(method)
        || HttpMethods.IsHead(method)
        || HttpMethods.IsOptions(method)
        || HttpMethods.IsTrace(method);
}
