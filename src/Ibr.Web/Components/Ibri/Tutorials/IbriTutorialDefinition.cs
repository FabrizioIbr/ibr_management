using Ibr.Web.Components.Ibri.Mascot;

namespace Ibr.Web.Components.Ibri.Tutorials;

/// <summary>Tipo de recurso visual que un paso de tutorial puede presentar.</summary>
public enum IbriTutorialVisualKind
{
    None = 0,
    DayBlocks = 1,
    Sequence = 2,
    FlexibleSplit = 3,
    Alternatives = 4,
    Flow = 5,
    Comparison = 6,
    Timeline = 7,
    PriorityOrder = 8,
    ProgressBars = 9,
    IndicatorGrid = 10,
    Chips = 11
}

/// <summary>Elemento de un recurso visual (bloque de dias, paso de flujo, indicador, etc.).</summary>
public sealed record IbriTutorialVisualItem(
    string Label,
    int Days = 0,
    string Tone = "brand",
    string? Note = null);

/// <summary>Representacion visual compacta y declarativa de un paso de tutorial.</summary>
public sealed record IbriTutorialVisual(
    IbriTutorialVisualKind Kind,
    IReadOnlyList<IbriTutorialVisualItem> Items,
    string? Caption = null);

/// <summary>Paso de un tutorial. El identificador de destino es estable y opcional.</summary>
public sealed record IbriTutorialStep(
    string Title,
    string Text,
    string Icon,
    IbriMascotState Mascot = IbriMascotState.Guiding,
    IbriTutorialVisual? Visual = null,
    string? Example = null,
    string? TargetElementId = null,
    string? HighlightLabel = null);

/// <summary>Definicion completa y reutilizable de un tutorial guiado.</summary>
public sealed record IbriTutorialDefinition(
    string Id,
    string Title,
    string Subtitle,
    string Icon,
    IReadOnlyList<IbriTutorialStep> Steps)
{
    public bool SupportsContextual => Steps.Any(step => !string.IsNullOrWhiteSpace(step.TargetElementId));
}
