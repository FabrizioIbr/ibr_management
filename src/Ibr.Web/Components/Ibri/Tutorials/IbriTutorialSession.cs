using Ibr.Web.Components.Ibri.Mascot;

namespace Ibr.Web.Components.Ibri.Tutorials;

/// <summary>
/// Estado de navegacion de un tutorial. Es independiente de la interfaz para poder probarse
/// sin renderizar y para compartir el mismo avance entre la ventana y el modo contextual.
/// </summary>
public sealed class IbriTutorialSession
{
    public IbriTutorialSession(IbriTutorialDefinition definition, int stepIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Steps.Count == 0) throw new ArgumentException("El tutorial necesita al menos un paso.", nameof(definition));

        Definition = definition;
        StepIndex = Math.Clamp(stepIndex, 0, definition.Steps.Count - 1);
    }

    public IbriTutorialDefinition Definition { get; }

    public int StepIndex { get; private set; }

    public bool IsFinished { get; private set; }

    public IbriTutorialStep Current => Definition.Steps[StepIndex];

    public int TotalSteps => Definition.Steps.Count;

    public int StepNumber => StepIndex + 1;

    public int ProgressPercent => IsFinished
        ? 100
        : (int)Math.Round((StepIndex + 1) * 100d / TotalSteps, MidpointRounding.AwayFromZero);

    public bool CanGoPrevious => StepIndex > 0;

    public bool CanGoNext => StepIndex < TotalSteps - 1;

    public string NextLabel => IsFinished || StepIndex == TotalSteps - 1 ? "Finalizar" : "Siguiente";

    public IbriMascotState MascotState => IsFinished ? IbriMascotState.Success : Current.Mascot;

    public void Next()
    {
        if (IsFinished) return;

        if (StepIndex < TotalSteps - 1)
        {
            StepIndex++;
            return;
        }

        IsFinished = true;
    }

    public void Previous()
    {
        if (IsFinished)
        {
            IsFinished = false;
            return;
        }

        if (StepIndex > 0) StepIndex--;
    }

    public void Finish()
    {
        IsFinished = true;
    }

    public void Restart()
    {
        StepIndex = 0;
        IsFinished = false;
    }
}
