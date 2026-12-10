using Ibr.Application.Ibri.Contracts;
using Ibr.Web.Components.Ibri.Chat;
using Ibr.Web.Components.Ibri.Core;
using Ibr.Web.Components.Ibri.Modules.Vacations;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace Ibr.Tests;

/// <summary>Renderiza la ventana sin navegador para detectar excepciones de composicion.</summary>
public sealed class IbriAssistantRenderTests
{
    [Fact]
    public async Task El_menu_por_categorias_y_la_categoria_renderizan_sin_error()
    {
        var capabilities = new IbriVacationsModule().Capabilities;
        var state = new IbriAssistantState();
        state.Open();

        var menu = await RenderAsync(state, capabilities);
        Assert.Contains(IbriCapabilityGroups.Learn, menu);
        Assert.Contains(IbriCapabilityGroups.Answers, menu);
        Assert.DoesNotContain("Asesor de planificación", menu);
        Assert.DoesNotContain("mpav", menu, StringComparison.OrdinalIgnoreCase);

        state.ShowGroup(IbriCapabilityGroups.Learn);
        var group = await RenderAsync(state, capabilities);
        Assert.Contains("descansos vacacionales", group, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("planifico las vacaciones", group, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Solo lectura", group);
    }

    [Fact]
    public void La_ventana_recupera_pointer_events_a_traves_del_aislamiento_css()
    {
        var root = FindRepositoryRoot();
        var assistantCss = File.ReadAllText(Path.Combine(root,
            "src", "Ibr.Web", "Components", "Ibri", "Core", "IbriAssistant.razor.css"));
        var windowCss = File.ReadAllText(Path.Combine(root,
            "src", "Ibr.Web", "Components", "Ibri", "Chat", "IbriAssistantWindow.razor.css"));

        // El selector directo con * no atraviesa componentes hijos en CSS aislado.
        Assert.Contains(".ibri-assistant ::deep > *", assistantCss);
        Assert.Matches(@"\.ibri-window\s*\{[^}]*pointer-events:\s*auto", windowCss);
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Ibr.Management.slnx"))) return directory.FullName;

        throw new DirectoryNotFoundException("No se encontró la raíz del repositorio.");
    }

    private static async Task<string> RenderAsync(IbriAssistantState state, IReadOnlyList<IbriCapability> capabilities)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IJSRuntime>(new NoopJsRuntime());
        await using var provider = services.BuildServiceProvider();

        var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(IbriAssistantWindow.Context)] = IbriContext.Empty("/control-vacaciones/dashboard"),
                [nameof(IbriAssistantWindow.Capabilities)] = capabilities,
                [nameof(IbriAssistantWindow.Session)] = state
            });
            var output = await renderer.RenderComponentAsync<IbriAssistantWindow>(parameters);
            return output.ToHtmlString();
        });
        await renderer.DisposeAsync();
        return html;
    }

    private sealed class NoopJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            ValueTask.FromResult(default(TValue)!);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            ValueTask.FromResult(default(TValue)!);
    }
}
