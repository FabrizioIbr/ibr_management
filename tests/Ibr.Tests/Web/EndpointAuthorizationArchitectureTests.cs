using Ibr.Tests.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Ibr.Tests.Web;

/// <summary>
/// Invariante de arquitectura: ningún endpoint de controlador puede quedar sin una regla de
/// autorización explícita (política o roles) salvo que sea <see cref="AllowAnonymousAttribute"/>.
/// Se ejecuta sobre el host real para ver el metadata que MVC combina (controlador + acción).
/// </summary>
public sealed class EndpointAuthorizationArchitectureTests
{
    [Fact]
    public void Every_controller_action_declares_authorization()
    {
        using var factory = new IbrWebApplicationFactory();
        var provider = factory.Services.GetRequiredService<IActionDescriptorCollectionProvider>();

        var offenders = new List<string>();

        foreach (var action in provider.ActionDescriptors.Items.OfType<ControllerActionDescriptor>())
        {
            var metadata = action.EndpointMetadata;
            if (metadata.OfType<IAllowAnonymous>().Any())
            {
                continue;
            }

            var hasExplicitRule = metadata
                .OfType<IAuthorizeData>()
                .Any(rule => !string.IsNullOrWhiteSpace(rule.Policy)
                    || !string.IsNullOrWhiteSpace(rule.Roles));

            if (!hasExplicitRule)
            {
                offenders.Add($"{action.ControllerName}.{action.ActionName}");
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Endpoints sin política/rol explícito: " + string.Join(", ", offenders));
    }
}
