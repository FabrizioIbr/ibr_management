using Ibr.Application.Ibri.Capabilities;
using Ibr.Application.Ibri.Contracts;
using Ibr.Web.Components.Ibri.Modules.Demo;
using Ibr.Web.Components.Ibri.Modules.Vacations;
using Ibr.Web.Components.Ibri.Tutorials;
using Microsoft.Extensions.DependencyInjection;

namespace Ibr.Web.Components.Ibri.Core;

/// <summary>Registro de las capacidades y del nucleo de Ibri en la aplicacion web.</summary>
public static class IbriServiceCollectionExtensions
{
    public static IServiceCollection AddIbri(this IServiceCollection services, bool includeDemoModule)
    {
        var registry = new IbriCapabilityRegistry();
        registry.Register(new IbriVacationsModule());

        if (includeDemoModule)
        {
            registry.Register(new IbriDemoModule());
        }

        services.AddSingleton<IIbriCapabilityRegistry>(registry);
        services.AddScoped<IbriContextualTutorialCoordinator>();
        return services;
    }
}
