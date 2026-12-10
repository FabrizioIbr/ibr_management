namespace Ibr.Web.Components.Ibri.Tutorials;

/// <summary>
/// Coordina el tutorial contextual que acompaña al usuario sobre una pantalla real. El host
/// escucha los cambios y resalta elementos por identificador estable; nunca ejecuta acciones
/// ni clics sobre la pagina.
/// </summary>
public sealed class IbriContextualTutorialCoordinator
{
    public IbriTutorialSession? Session { get; private set; }

    public bool IsActive => Session is not null;

    public event Func<Task>? Changed;

    public async Task StartAsync(IbriTutorialDefinition definition, int stepIndex = 0)
    {
        Session = new IbriTutorialSession(definition, stepIndex);
        await NotifyAsync();
    }

    public async Task NextAsync()
    {
        if (Session is null) return;
        Session.Next();
        await NotifyAsync();
    }

    public async Task PreviousAsync()
    {
        if (Session is null) return;
        Session.Previous();
        await NotifyAsync();
    }

    public async Task StopAsync()
    {
        if (Session is null) return;
        Session = null;
        await NotifyAsync();
    }

    /// <summary>La navegacion cancela el tutorial contextual; el de ventana conserva su estado.</summary>
    public Task OnRouteChangedAsync() => StopAsync();

    private async Task NotifyAsync()
    {
        if (Changed is { } handlers)
        {
            foreach (var handler in handlers.GetInvocationList().Cast<Func<Task>>())
            {
                await handler();
            }
        }
    }
}
