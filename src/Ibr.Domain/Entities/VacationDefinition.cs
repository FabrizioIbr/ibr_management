namespace Ibr.Domain.Entities;

public class VacationDefinition
{
    public int DefinitionId { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string? VacationTypeCode { get; set; }
    public string? VacationTypeName { get; set; }
    public DateTime? LastSyncAt { get; set; }

    public const string TipoLegales = "legales";
    public const string TipoLegalesVencidas = "legales_vencidas";
    public const string TipoDiasAdministrativos = "dias_administrativos";

    /// <summary>Definición de Buk que representa la bolsa de días vencidos (Caja B).</summary>
    public const int DefinicionLegalesVencidasId = 16;

    /// <summary>Días que no generan vencimiento (administrativos): el saldo no caduca.</summary>
    public bool EsNoVencible =>
        string.Equals(VacationTypeCode, TipoDiasAdministrativos, StringComparison.OrdinalIgnoreCase)
        || string.Equals(Code, TipoDiasAdministrativos, StringComparison.OrdinalIgnoreCase);

    /// <summary>Buk ya los trata como vencidas: vienen con <c>expiration_date</c> null porque ya caducaron.</summary>
    public bool EsVencidasPorBuk =>
        string.Equals(VacationTypeCode, TipoLegalesVencidas, StringComparison.OrdinalIgnoreCase)
        || string.Equals(Code, TipoLegalesVencidas, StringComparison.OrdinalIgnoreCase);
}
