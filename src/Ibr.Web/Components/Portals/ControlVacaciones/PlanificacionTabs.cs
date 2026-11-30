namespace Ibr.Web.Components.Portals.ControlVacaciones;

/// <summary>Definición única de pestañas del planificador (barra visible y RadzenTabs).</summary>
public sealed record PlanificacionTabDefinition(int Index, string Key, string Label);

public static class PlanificacionTabs
{
    public const int Planificacion = 0;
    public const int Envio = 1;
    public const int Conciliacion = 2;
    public const int Historial = 3;
    public const int SimuladorOculto = 4;

    /// <summary>El simulador se conserva en el archivo, pero no se muestra hasta nueva decisión funcional.</summary>
    public static bool MostrarSimuladorPostergacion => false;

    public static readonly IReadOnlyList<PlanificacionTabDefinition> All =
    [
        new(Planificacion, "planificacion", "Planificación por periodo"),
        new(Envio, "envio", "Envío de planificación"),
        new(Conciliacion, "conciliacion", "Conciliación de solicitudes planificadas"),
        new(Historial, "historial", "Historial de periodos y bolsas")
    ];

    public static string Label(int index) =>
        All.FirstOrDefault(tab => tab.Index == index)?.Label ?? "Planificación por periodo";
}
