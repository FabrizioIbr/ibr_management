namespace Ibr.Web.Components.Ibri.Mascot;

/// <summary>Expresiones disponibles de la mascota Ibri.</summary>
public enum IbriMascotState
{
    Idle = 0,
    Happy = 1,
    Blink = 2,
    Speaking = 3,
    Thinking = 4,
    Guiding = 5,
    Analyzing = 6,
    Success = 7
}

public static class IbriMascotStateExtensions
{
    public static string ToFile(this IbriMascotState state) => state switch
    {
        IbriMascotState.Idle => "ibri-idle.png",
        IbriMascotState.Happy => "ibri-happy.png",
        IbriMascotState.Blink => "ibri-blink.png",
        IbriMascotState.Speaking => "ibri-speaking.png",
        IbriMascotState.Thinking => "ibri-thinking.png",
        IbriMascotState.Guiding => "ibri-guiding.png",
        IbriMascotState.Analyzing => "ibri-analyzing.png",
        IbriMascotState.Success => "ibri-success.png",
        _ => "ibri-idle.png"
    };

    public static string ToCss(this IbriMascotState state) => state switch
    {
        IbriMascotState.Idle => "idle",
        IbriMascotState.Happy => "happy",
        IbriMascotState.Blink => "blink",
        IbriMascotState.Speaking => "speaking",
        IbriMascotState.Thinking => "thinking",
        IbriMascotState.Guiding => "guiding",
        IbriMascotState.Analyzing => "analyzing",
        IbriMascotState.Success => "success",
        _ => "idle"
    };

    public static string Label(this IbriMascotState state) => state switch
    {
        IbriMascotState.Idle => "Atento",
        IbriMascotState.Happy => "Feliz",
        IbriMascotState.Blink => "Parpadeo",
        IbriMascotState.Speaking => "Hablando",
        IbriMascotState.Thinking => "Pensando",
        IbriMascotState.Guiding => "Guía",
        IbriMascotState.Analyzing => "Analizando",
        IbriMascotState.Success => "Listo",
        _ => "Atento"
    };
}
