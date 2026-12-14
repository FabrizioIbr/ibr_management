namespace Ibr.Application.Remuneraciones;

/// <summary>
/// Diagnóstico temporal de INC-01. Deshabilitado por defecto; solo registra el EmployeeID
/// configurado y no altera cálculos ni datos.
/// </summary>
public sealed class VacationDiagnosticsOptions
{
    public const string SectionName = "Remuneraciones:Diagnostics";

    public bool Enabled { get; set; }

    /// <summary>EmployeeID a instrumentar. En la investigación INC-01 se usa 6801.</summary>
    public int EmployeeId { get; set; }
}
