namespace Ibr.Infrastructure.Buk;

/// <summary>
/// Marcadores de <c>Empleados.MotivoCese</c> que produce la etapa de detección. No representan un
/// cese confirmado: sirven para excluir al colaborador de los procesos operativos y para que una
/// revisión humana posterior lo confirme o lo recupere. Nunca llevan <c>FechaCese</c>.
/// </summary>
internal static class EmployeeDetection
{
    public const string InactivoDetectado = "Inactivo detectado por Buk";

    public const string Inexistente = "Inexistente en Buk - Advertencia";

    public static bool IsMarker(string? motivo) =>
        string.Equals(motivo, InactivoDetectado, StringComparison.Ordinal)
        || string.Equals(motivo, Inexistente, StringComparison.Ordinal);
}
