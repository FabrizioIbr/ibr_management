namespace Ibr.Domain.Entities;

/// <summary>Valores de <c>Vacaciones_Periodos.Origen</c>.</summary>
public static class VacationPeriodOrigin
{
    /// <summary>Fila sincronizada desde la API de Buk.</summary>
    public const string Api = "api";

    /// <summary>Fila inyectada por la Base Maestra (Excel).</summary>
    public const string Master = "master";

    /// <summary>Fila importada desde el Excel sin pasar por el lote maestro.</summary>
    public const string Excel = "excel";
}
